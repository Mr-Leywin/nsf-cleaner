using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace NsfCleaner.Core.Updates;

public enum UpdateCheckStatus
{
    /// <summary>A newer release is out (<see cref="UpdateCheckResult.Release"/>).</summary>
    Available,

    UpToDate,

    /// <summary>No published release with the app files (or none at all).</summary>
    NoRelease,

    /// <summary>No connection, GitHub refused, or the answer was unusable (<see cref="UpdateCheckResult.Problem"/>).</summary>
    Failed,
}

public sealed record UpdateCheckResult(UpdateCheckStatus Status, ReleaseInfo? Release = null, string? Problem = null);

/// <summary>Talks to GitHub: what the latest release is, and its files.</summary>
public interface IUpdateClient
{
    Task<UpdateCheckResult> CheckAsync(Version current, CancellationToken cancellationToken);

    /// <summary>
    /// Downloads the release's exe into <paramref name="targetFile"/> and proves it is the published file:
    /// the size GitHub lists, the SHA-256 in the release's .sha256 file, and the product name and version
    /// in the exe itself. Anything else deletes the file and throws <see cref="UpdateVerificationException"/>.
    /// </summary>
    Task DownloadAsync(ReleaseInfo release, string targetFile, IProgress<long>? progress, CancellationToken cancellationToken);
}

/// <summary>The downloaded file is not the published one; it has been deleted.</summary>
public sealed class UpdateVerificationException(string message) : Exception(message);

/// <inheritdoc cref="IUpdateClient" />
public sealed class UpdateClient : IUpdateClient
{
    private const string ProductName = "NSF Cleaner";
    private const int MaxAttempts = 6;

    /// <summary>Waits 1, 2, 3… times this between attempts; tests shorten it.</summary>
    internal TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);
    private readonly HttpClient _http;

    /// <param name="handler">Tests pass a fake; the app uses a plain HTTPS handler.</param>
    public UpdateClient(HttpMessageHandler? handler = null, string? userAgentVersion = null)
    {
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan, // each call has its own limit
        };

        // A generic product name; nothing about the user or the machine.
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NSF-Cleaner", userAgentVersion ?? "1"));
    }

    public async Task<UpdateCheckResult> CheckAsync(Version current, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, UpdateSource.LatestReleaseApi);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            using var response = await _http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(UpdateCheckStatus.NoRelease);
            }

            if (!response.IsSuccessStatusCode)
            {
                var reason = response.StatusCode is HttpStatusCode.Forbidden or (HttpStatusCode)429
                    ? "GitHub şu an çok fazla istek aldığını söylüyor; daha sonra yeniden denenecek"
                    : $"GitHub yanıtı: {(int)response.StatusCode}";
                return new UpdateCheckResult(UpdateCheckStatus.Failed, Problem: reason);
            }

            var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            var release = ReleaseInfo.Parse(json, out var problem);
            if (release is null)
            {
                return new UpdateCheckResult(UpdateCheckStatus.NoRelease, Problem: problem);
            }

            return release.Version > UpdateVersions.Normalize(current)
                ? new UpdateCheckResult(UpdateCheckStatus.Available, release)
                : new UpdateCheckResult(UpdateCheckStatus.UpToDate, release);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Failed, Problem: "GitHub zamanında yanıt vermedi");
        }
        catch (HttpRequestException ex)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Failed, Problem: "GitHub'a bağlanılamadı (" + ex.Message + ")");
        }
    }

    public async Task DownloadAsync(ReleaseInfo release, string targetFile, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(release);
        var expected = await ReadChecksumAsync(release.Checksum, cancellationToken).ConfigureAwait(false);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(targetFile))!);

        try
        {
            long written = 0;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var file = new FileStream(targetFile, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                var lastReport = Stopwatch.StartNew();

                // Connections that drop half way are common on some networks: carry on from the last byte.
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        using var request = new HttpRequestMessage(HttpMethod.Get, release.Executable);
                        if (written > 0)
                        {
                            request.Headers.Range = new RangeHeaderValue(written, null);
                        }

                        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                        response.EnsureSuccessStatusCode();
                        if (written > 0 && (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange?.From != written))
                        {
                            // The server sent the whole file again: start over.
                            written = 0;
                            hash.GetHashAndReset();
                            file.SetLength(0);
                            file.Position = 0;
                        }

                        if (response.Content.Headers.ContentLength is { } length && length != release.ExecutableSize - written)
                        {
                            throw new UpdateVerificationException($"Dosya boyutu beklenenden farklı ({written + length:N0} / {release.ExecutableSize:N0} bayt).");
                        }

                        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                        int read;
                        while ((read = await ReadWithStallLimitAsync(source, buffer, cancellationToken).ConfigureAwait(false)) > 0)
                        {
                            written += read;
                            if (written > release.ExecutableSize)
                            {
                                throw new UpdateVerificationException("Dosya beklenenden büyük.");
                            }

                            hash.AppendData(buffer, 0, read);
                            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                            if (lastReport.ElapsedMilliseconds >= 100)
                            {
                                progress?.Report(written);
                                lastReport.Restart();
                            }
                        }
                    }
                    catch (Exception ex) when (ex is HttpRequestException or IOException
                                               && attempt < MaxAttempts && !cancellationToken.IsCancellationRequested)
                    {
                        // dropped: wait a little and ask for the rest
                    }

                    if (written >= release.ExecutableSize || attempt >= MaxAttempts)
                    {
                        break;
                    }

                    await Task.Delay(RetryDelay * attempt, cancellationToken).ConfigureAwait(false);
                }

                await file.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            progress?.Report(written);
            var actual = Convert.ToHexStringLower(hash.GetHashAndReset());

            if (written != release.ExecutableSize)
            {
                throw new UpdateVerificationException($"İndirme yarım kaldı ({written:N0} / {release.ExecutableSize:N0} bayt).");
            }

            if (!string.Equals(actual, expected, StringComparison.Ordinal))
            {
                throw new UpdateVerificationException("SHA-256 değeri sürümdekiyle eşleşmiyor; dosya bozuk ya da değiştirilmiş.");
            }

            var info = FileVersionInfo.GetVersionInfo(targetFile);
            if (!string.Equals(info.ProductName, ProductName, StringComparison.Ordinal)
                || !UpdateVersions.TryParse(StripMetadata(info.ProductVersion), out var fileVersion)
                || fileVersion != release.Version)
            {
                throw new UpdateVerificationException(
                    $"İndirilen dosya NSF Cleaner {release.VersionText} değil ({info.ProductName} {info.ProductVersion}).");
            }
        }
        catch
        {
            TryDelete(targetFile);
            throw;
        }
    }

    /// <summary>"&lt;64 hex&gt; *NSFCleaner.exe" (sha256sum format) or the bare hash.</summary>
    internal static string? ParseChecksum(string text)
    {
        var first = text.Trim().Split([' ', '\t', '\r', '\n', '*'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return first is { Length: 64 } && first.All(Uri.IsHexDigit) ? first.ToLowerInvariant() : null;
    }

    private async Task<string> ReadChecksumAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await _http.GetAsync(uri, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        return ParseChecksum(text.Length > 4096 ? string.Empty : text)
            ?? throw new UpdateVerificationException("Sürümün SHA-256 dosyası okunamadı.");
    }

    /// <summary>A connection that stops sending for a minute is given up instead of hanging forever.</summary>
    private static async Task<int> ReadWithStallLimitAsync(Stream source, byte[] buffer, CancellationToken cancellationToken)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stall.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            return await source.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new HttpRequestException("Bağlantı bir dakikadır veri göndermiyor.");
        }
    }

    private static string? StripMetadata(string? version)
    {
        if (version is null)
        {
            return null;
        }

        var plus = version.IndexOf('+');
        return plus >= 0 ? version[..plus] : version;
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // a temp file; the next attempt overwrites it
        }
    }
}
