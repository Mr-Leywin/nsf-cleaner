using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using NsfCleaner.Core.Config;
using NsfCleaner.Core.Updates;
using NsfCleaner.Tests.TestSupport;

namespace NsfCleaner.Tests.Updates;

/// <summary>
/// Reading GitHub's release answer, downloading and verifying, and swapping the exe. HTTP goes to a
/// fake handler (never the network); files live in temp folders.
/// </summary>
public class UpdateCoreTests
{
    private const string Download = "https://github.com/Mr-Leywin/nsf-cleaner/releases/download/";

    private static string ReleaseJson(
        string tag = "v1.2.0",
        bool draft = false,
        bool prerelease = false,
        string? exeUrl = null,
        bool withChecksum = true,
        long size = 1234) =>
        $$"""
        {
          "tag_name": "{{tag}}", "name": "NSF Cleaner {{tag}}", "draft": {{(draft ? "true" : "false")}}, "prerelease": {{(prerelease ? "true" : "false")}},
          "html_url": "https://github.com/Mr-Leywin/nsf-cleaner/releases/tag/{{tag}}",
          "published_at": "2026-12-21T10:00:00Z", "body": "notes",
          "assets": [
            { "name": "NSFCleaner.exe", "size": {{size}}, "browser_download_url": "{{exeUrl ?? Download + tag + "/NSFCleaner.exe"}}" }
            {{(withChecksum ? $", {{ \"name\": \"NSFCleaner.exe.sha256\", \"size\": 80, \"browser_download_url\": \"{Download}{tag}/NSFCleaner.exe.sha256\" }}" : string.Empty)}}
          ]
        }
        """;

    [Fact]
    public void A_published_release_with_both_files_is_read()
    {
        var release = ReleaseInfo.Parse(ReleaseJson(), out var problem);

        Assert.Null(problem);
        Assert.NotNull(release);
        Assert.Equal("1.2.0", release.VersionText);
        Assert.Equal(1234, release.ExecutableSize);
        Assert.Equal(new Uri(Download + "v1.2.0/NSFCleaner.exe"), release.Executable);
        Assert.Equal(new Uri(Download + "v1.2.0/NSFCleaner.exe.sha256"), release.Checksum);
        Assert.Equal(new Uri("https://github.com/Mr-Leywin/nsf-cleaner/releases/tag/v1.2.0"), release.Page);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero), release.PublishedAt);
    }

    [Theory]
    [InlineData("draft")]
    [InlineData("prerelease")]
    [InlineData("beta tag")]
    [InlineData("no version")]
    [InlineData("no checksum")]
    [InlineData("other repository")]
    [InlineData("plain http")]
    [InlineData("empty file")]
    [InlineData("not json")]
    public void Anything_but_a_usable_release_of_this_app_is_refused(string kind)
    {
        var json = kind switch
        {
            "draft" => ReleaseJson(draft: true),
            "prerelease" => ReleaseJson(prerelease: true),
            "beta tag" => ReleaseJson(tag: "v1.2.0-beta"),
            "no version" => ReleaseJson(tag: "latest"),
            "no checksum" => ReleaseJson(withChecksum: false),
            "other repository" => ReleaseJson(exeUrl: "https://github.com/someone/else/releases/download/v1.2.0/NSFCleaner.exe"),
            "plain http" => ReleaseJson(exeUrl: "http://github.com/Mr-Leywin/nsf-cleaner/releases/download/v1.2.0/NSFCleaner.exe"),
            "empty file" => ReleaseJson(size: 0),
            _ => "<html>",
        };

        Assert.Null(ReleaseInfo.Parse(json, out var problem));
        Assert.False(string.IsNullOrEmpty(problem));
    }

    [Theory]
    [InlineData("v1.1.0", "1.1.0")]
    [InlineData("1.10.2", "1.10.2")]
    [InlineData("V2.0.1", "2.0.1")]
    [InlineData("1.1.0.0", "1.1.0")]
    [InlineData("1.1.0.3", "1.1.0.3")]
    public void Versions_are_read_from_tags(string tag, string expected)
    {
        Assert.True(UpdateVersions.TryParse(tag, out var version));
        Assert.Equal(expected, UpdateVersions.Format(version));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("v1")]
    [InlineData("2.0")]
    [InlineData("1.2.0-rc1")]
    [InlineData("1.2.0+abc")]
    [InlineData("vNext")]
    public void Anything_else_is_not_a_version(string? tag) => Assert.False(UpdateVersions.TryParse(tag, out _));

    [Fact]
    public void Versions_compare_by_number_not_by_text()
    {
        UpdateVersions.TryParse("1.10.0", out var ten);
        UpdateVersions.TryParse("1.9.0", out var nine);
        Assert.True(ten > nine);
        Assert.Equal(UpdateVersions.Normalize(new Version(1, 1, 0)), UpdateVersions.Normalize(new Version(1, 1, 0, 0)));
    }

    [Theory]
    [InlineData("806d70280bdc38789659f67aa2d10bf9b6ba944f825c4018a12a13608f794abd *NSFCleaner.exe\n")]
    [InlineData("806D70280BDC38789659F67AA2D10BF9B6BA944F825C4018A12A13608F794ABD")]
    [InlineData("  806d70280bdc38789659f67aa2d10bf9b6ba944f825c4018a12a13608f794abd  NSFCleaner.exe")]
    public void The_checksum_file_is_read_in_sha256sum_format(string text) =>
        Assert.Equal("806d70280bdc38789659f67aa2d10bf9b6ba944f825c4018a12a13608f794abd", UpdateClient.ParseChecksum(text));

    [Theory]
    [InlineData("")]
    [InlineData("not a hash")]
    [InlineData("806d70280bdc38789659f67aa2d10bf9b6ba944f825c4018a12a13608f794ab")]
    public void A_broken_checksum_file_is_refused(string text) => Assert.Null(UpdateClient.ParseChecksum(text));

    [Fact]
    public async Task Check_reports_a_newer_release_the_same_one_or_none()
    {
        var github = new FakeGitHub { [UpdateSource.LatestReleaseApi.AbsoluteUri] = Ok(ReleaseJson(tag: "v1.2.0")) };
        var client = new UpdateClient(github, "1.1.0");

        var newer = await client.CheckAsync(new Version(1, 1, 0), TestContext.Current.CancellationToken);
        var same = await client.CheckAsync(new Version(1, 2, 0), TestContext.Current.CancellationToken);
        var older = await client.CheckAsync(new Version(1, 3, 0), TestContext.Current.CancellationToken);

        Assert.Equal(UpdateCheckStatus.Available, newer.Status);
        Assert.Equal("1.2.0", newer.Release?.VersionText);
        Assert.Equal(UpdateCheckStatus.UpToDate, same.Status);
        Assert.Equal(UpdateCheckStatus.UpToDate, older.Status);

        // Only GitHub's release list is asked, with a generic user agent and nothing else.
        var request = github.Requests[0];
        Assert.Equal(UpdateSource.LatestReleaseApi, request.RequestUri);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("NSF-Cleaner/1.1.0", request.Headers.UserAgent.ToString());
        Assert.Null(request.Content);
        Assert.All(github.Requests, r => Assert.Equal(UpdateSource.LatestReleaseApi, r.RequestUri));
    }

    [Fact]
    public async Task Check_survives_no_release_errors_and_no_connection()
    {
        var token = TestContext.Current.CancellationToken;
        var none = await new UpdateClient(new FakeGitHub()).CheckAsync(new Version(1, 1, 0), token);
        var limited = await new UpdateClient(new FakeGitHub { [UpdateSource.LatestReleaseApi.AbsoluteUri] = new HttpResponseMessage(HttpStatusCode.Forbidden) })
            .CheckAsync(new Version(1, 1, 0), token);
        var offline = await new UpdateClient(new FakeGitHub { Offline = true }).CheckAsync(new Version(1, 1, 0), token);
        var broken = await new UpdateClient(new FakeGitHub { [UpdateSource.LatestReleaseApi.AbsoluteUri] = Ok("{\"message\":\"odd\"}") })
            .CheckAsync(new Version(1, 1, 0), token);

        Assert.Equal(UpdateCheckStatus.NoRelease, none.Status);
        Assert.Equal(UpdateCheckStatus.Failed, limited.Status);
        Assert.Contains("çok fazla istek", limited.Problem, StringComparison.Ordinal);
        Assert.Equal(UpdateCheckStatus.Failed, offline.Status);
        Assert.Contains("bağlanılamadı", offline.Problem, StringComparison.Ordinal);
        Assert.Equal(UpdateCheckStatus.NoRelease, broken.Status);
    }

    /// <summary>The published app file: this build's NSFCleaner.dll carries the same product name and version resources as the exe.</summary>
    private static byte[] AppFile => File.ReadAllBytes(typeof(NsfCleaner.UI.MainWindow).Assembly.Location);

    private static (ReleaseInfo Release, FakeGitHub GitHub) Published(byte[] file, string version, string? checksum = null, long? listedSize = null)
    {
        var json = ReleaseJson(tag: "v" + version, size: listedSize ?? file.Length);
        var release = ReleaseInfo.Parse(json, out _)!;
        var sum = checksum ?? Convert.ToHexStringLower(SHA256.HashData(file));
        var github = new FakeGitHub
        {
            [release.Checksum.AbsoluteUri] = Ok($"{sum} *NSFCleaner.exe\n"),
            [release.Executable.AbsoluteUri] = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(file) },
        };
        return (release, github);
    }

    [Fact]
    public async Task A_download_matching_the_published_checksum_product_and_version_is_kept()
    {
        using var temp = new TempDirectory();
        var file = AppFile;
        var (release, github) = Published(file, NsfCleaner.UI.Services.AppVersion.Text);
        var target = temp.Combine("NSFCleaner-new.exe");
        var reported = new List<long>();

        await new UpdateClient(github).DownloadAsync(release, target, new SyncProgress(reported.Add), TestContext.Current.CancellationToken);

        Assert.Equal(file, await File.ReadAllBytesAsync(target, TestContext.Current.CancellationToken));
        Assert.Equal(file.Length, reported[^1]);
    }

    [Theory]
    [InlineData("checksum")]
    [InlineData("listed size")]
    [InlineData("version")]
    [InlineData("product")]
    public async Task A_download_that_is_not_the_published_file_is_deleted(string wrong)
    {
        using var temp = new TempDirectory();
        var file = wrong == "product" ? Encoding.UTF8.GetBytes("MZ not the app") : AppFile;
        var version = wrong == "version" ? "9.9.9" : NsfCleaner.UI.Services.AppVersion.Text;
        var (release, github) = Published(
            file,
            version,
            checksum: wrong == "checksum" ? new string('0', 64) : null,
            listedSize: wrong == "listed size" ? file.Length + 10 : null);
        var target = temp.Combine("NSFCleaner-new.exe");

        await Assert.ThrowsAsync<UpdateVerificationException>(
            () => new UpdateClient(github).DownloadAsync(release, target, null, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(target));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_connection_that_drops_half_way_carries_on_from_the_last_byte(bool serverHonoursRange)
    {
        using var temp = new TempDirectory();
        var file = AppFile;
        var (release, github) = Published(file, NsfCleaner.UI.Services.AppVersion.Text);
        var server = new DroppingFileServer(github, release.Executable, file, dropAfter: file.Length / 3, drops: 2, serverHonoursRange);
        var target = temp.Combine("NSFCleaner-new.exe");

        await new UpdateClient(server) { RetryDelay = TimeSpan.Zero }.DownloadAsync(release, target, null, TestContext.Current.CancellationToken);

        Assert.Equal(file, await File.ReadAllBytesAsync(target, TestContext.Current.CancellationToken));
        Assert.Equal(3, server.FileRequests.Count);
        Assert.Null(server.FileRequests[0]);
        Assert.Equal(file.Length / 3, server.FileRequests[1]);
    }

    [Fact]
    public async Task A_connection_that_keeps_dropping_gives_up_and_deletes_the_part()
    {
        using var temp = new TempDirectory();
        var file = AppFile;
        var (release, github) = Published(file, NsfCleaner.UI.Services.AppVersion.Text);
        var server = new DroppingFileServer(github, release.Executable, file, dropAfter: 1000, drops: int.MaxValue, honoursRange: true);
        var target = temp.Combine("NSFCleaner-new.exe");

        await Assert.ThrowsAnyAsync<Exception>(
            () => new UpdateClient(server) { RetryDelay = TimeSpan.Zero }.DownloadAsync(release, target, null, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(target));
        Assert.Equal(6, server.FileRequests.Count);
    }

    [Fact]
    public async Task A_stopped_download_leaves_nothing_behind()
    {
        using var temp = new TempDirectory();
        var (release, github) = Published(AppFile, NsfCleaner.UI.Services.AppVersion.Text);
        var target = temp.Combine("NSFCleaner-new.exe");
        using var stop = new CancellationTokenSource();
        stop.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new UpdateClient(github).DownloadAsync(release, target, null, stop.Token));
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void The_new_exe_takes_the_old_ones_place_and_the_old_one_is_removed_later()
    {
        using var temp = new TempDirectory();
        var current = temp.CreateFile(@"app\NSFCleaner.exe", "old version");
        var downloaded = temp.CreateFile(@"download\NSFCleaner-1.2.0.exe", "new version");

        Assert.True(ExecutableSwap.CanReplace(current, out var problem), problem);
        var old = ExecutableSwap.Replace(current, downloaded);

        Assert.Equal("new version", File.ReadAllText(current));
        Assert.Equal(current + ".old", old);
        Assert.Equal("old version", File.ReadAllText(old));
        Assert.False(File.Exists(current + ".new"));

        Assert.Equal(1, ExecutableSwap.CleanUpLeftovers(current));
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(current));
        Assert.Equal(["NSFCleaner.exe"], Directory.GetFiles(temp.Combine("app")).Select(Path.GetFileName));
    }

    [Fact]
    public void An_old_exe_that_is_still_running_steps_aside_under_another_name()
    {
        using var temp = new TempDirectory();
        var current = temp.CreateFile(@"app\NSFCleaner.exe", "1.2.0");
        var locked = temp.CreateFile(@"app\NSFCleaner.exe.old", "1.1.0, still running");
        var downloaded = temp.CreateFile("NSFCleaner-1.3.0.exe", "1.3.0");

        string old;
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            old = ExecutableSwap.Replace(current, downloaded);
            Assert.Equal(1, ExecutableSwap.CleanUpLeftovers(current)); // only the unlocked one goes now
        }

        Assert.Equal(current + ".old1", old);
        Assert.Equal("1.3.0", File.ReadAllText(current));
        Assert.Equal(1, ExecutableSwap.CleanUpLeftovers(current));
    }

    [Fact]
    public void When_the_new_file_cannot_be_copied_the_running_exe_is_untouched()
    {
        using var temp = new TempDirectory();
        var current = temp.CreateFile(@"app\NSFCleaner.exe", "old version");

        Assert.ThrowsAny<IOException>(() => ExecutableSwap.Replace(current, temp.Combine("missing.exe")));
        Assert.Equal("old version", File.ReadAllText(current));
        Assert.Equal(["NSFCleaner.exe"], Directory.GetFiles(temp.Combine("app")).Select(Path.GetFileName));
        Assert.False(ExecutableSwap.CanReplace(temp.Combine("nothing.exe"), out _));
    }

    [Fact]
    public void Update_settings_default_to_checking_and_keep_only_a_valid_skipped_version()
    {
        Assert.True(AppSettings.Default.Updates.CheckAutomatically);

        var (valid, _) = SettingsValidator.Normalize(AppSettings.Default with { Updates = new UpdateSettings { SkippedVersion = "v1.2.0" } });
        var (invalid, _) = SettingsValidator.Normalize(AppSettings.Default with { Updates = new UpdateSettings { SkippedVersion = "soon" } });
        var (missing, _) = SettingsValidator.Normalize(AppSettings.Default with { Updates = null! });

        Assert.Equal("1.2.0", valid.Updates.SkippedVersion);
        Assert.Null(invalid.Updates.SkippedVersion);
        Assert.True(missing.Updates.CheckAutomatically);
    }

    private static HttpResponseMessage Ok(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8) };

    private sealed class SyncProgress(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }

    /// <summary>Serves the app file but drops the connection after <c>dropAfter</c> bytes, <c>drops</c> times.</summary>
    private sealed class DroppingFileServer(FakeGitHub others, Uri fileUri, byte[] file, int dropAfter, int drops, bool honoursRange) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _others = new(others);
        private int _dropped;

        /// <summary>The Range start of each request for the file (<c>null</c>: from the beginning).</summary>
        public List<long?> FileRequests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri != fileUri)
            {
                return _others.SendAsync(request, cancellationToken);
            }

            var from = request.Headers.Range?.Ranges.First().From;
            FileRequests.Add(from);
            var start = honoursRange ? (int)(from ?? 0) : 0;
            var body = file.AsMemory(start).ToArray();
            var drop = _dropped++ < drops;
            var response = new HttpResponseMessage(start > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
            {
                Content = new StreamContent(new DroppingStream(body, drop ? dropAfter : int.MaxValue)),
            };
            response.Content.Headers.ContentLength = body.Length;
            if (start > 0)
            {
                response.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(start, file.Length - 1, file.Length);
            }

            return Task.FromResult(response);
        }
    }

    private sealed class DroppingStream(byte[] data, int dropAfter) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Position >= dropAfter)
            {
                throw new IOException("An existing connection was forcibly closed by the remote host.");
            }

            return base.Read(buffer, offset, (int)Math.Min(count, dropAfter - Position));
        }

        public override int Read(Span<byte> buffer)
        {
            var copy = new byte[buffer.Length];
            var read = Read(copy, 0, copy.Length);
            copy.AsSpan(0, read).CopyTo(buffer);
            return read;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Read(buffer.Span));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Task.FromResult(Read(buffer.AsSpan(offset, count)));
    }

    /// <summary>Answers from a table; anything not in it is a 404. Records every request.</summary>
    private sealed class FakeGitHub : HttpMessageHandler
    {
        private readonly Dictionary<string, HttpResponseMessage> _answers = new(StringComparer.Ordinal);

        public HttpResponseMessage this[string url]
        {
            set => _answers[url] = value;
        }

        public bool Offline { get; init; }

        public List<HttpRequestMessage> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            if (Offline)
            {
                throw new HttpRequestException("No such host is known.");
            }

            if (!_answers.TryGetValue(request.RequestUri!.AbsoluteUri, out var answer))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            // A fresh copy each time, so one answer serves several requests.
            var copy = new HttpResponseMessage(answer.StatusCode);
            if (answer.Content is not null)
            {
                var bytes = await answer.Content.ReadAsByteArrayAsync(cancellationToken);
                copy.Content = new ByteArrayContent(bytes);
                copy.Content.Headers.ContentLength = bytes.Length;
            }

            return copy;
        }
    }
}
