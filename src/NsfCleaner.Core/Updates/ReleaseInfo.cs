using System.Globalization;
using System.Text.Json;

namespace NsfCleaner.Core.Updates;

/// <summary>Where updates come from: the project's GitHub releases, nothing else.</summary>
public static class UpdateSource
{
    public const string Repository = "Mr-Leywin/nsf-cleaner";

    public const string ExecutableName = "NSFCleaner.exe";

    public const string ChecksumName = ExecutableName + ".sha256";

    /// <summary>The newest published (not draft, not pre-release) release.</summary>
    public static Uri LatestReleaseApi { get; } = new($"https://api.github.com/repos/{Repository}/releases/latest");

    public static Uri ReleasesPage { get; } = new($"https://github.com/{Repository}/releases");

    /// <summary>Release files are only ever taken from here (GitHub then redirects to its file host).</summary>
    public const string DownloadPrefix = $"https://github.com/{Repository}/releases/download/";

    public const string PagePrefix = $"https://github.com/{Repository}/releases/";
}

/// <summary>A published release that carries the app and its checksum.</summary>
public sealed record ReleaseInfo(
    Version Version,
    string Tag,
    string Name,
    string Notes,
    Uri Page,
    Uri Executable,
    long ExecutableSize,
    Uri Checksum,
    DateTimeOffset? PublishedAt)
{
    /// <summary>"1.1.0".</summary>
    public string VersionText => UpdateVersions.Format(Version);

    /// <summary>
    /// Reads GitHub's "latest release" answer. Returns <c>null</c>, with the reason, for anything that is
    /// not a usable release of this app: a draft or pre-release, a tag that is not a version, a missing
    /// file, or a download address outside this repository's releases.
    /// </summary>
    public static ReleaseInfo? Parse(string json, out string? problem)
    {
        problem = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                problem = "beklenmeyen yanıt";
                return null;
            }

            if (Bool(root, "draft") || Bool(root, "prerelease"))
            {
                problem = "son sürüm henüz yayımlanmamış";
                return null;
            }

            var tag = String(root, "tag_name") ?? string.Empty;
            if (!UpdateVersions.TryParse(tag, out var version))
            {
                problem = $"sürüm etiketi anlaşılamadı ({tag})";
                return null;
            }

            Uri? exe = null, sum = null;
            long size = 0;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = String(asset, "name");
                    var url = String(asset, "browser_download_url");
                    if (name is null || url is null || !IsDownload(url))
                    {
                        continue;
                    }

                    if (string.Equals(name, UpdateSource.ExecutableName, StringComparison.OrdinalIgnoreCase))
                    {
                        exe = new Uri(url);
                        size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var bytes) ? bytes : 0;
                    }
                    else if (string.Equals(name, UpdateSource.ChecksumName, StringComparison.OrdinalIgnoreCase))
                    {
                        sum = new Uri(url);
                    }
                }
            }

            if (exe is null || sum is null || size <= 0)
            {
                problem = "sürümde uygulama dosyası ya da SHA-256 dosyası yok";
                return null;
            }

            var pageText = String(root, "html_url");
            var page = pageText is not null && pageText.StartsWith(UpdateSource.PagePrefix, StringComparison.Ordinal)
                ? new Uri(pageText)
                : UpdateSource.ReleasesPage;
            var published = String(root, "published_at") is { } p
                && DateTimeOffset.TryParse(p, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : (DateTimeOffset?)null;

            return new ReleaseInfo(version, tag, String(root, "name") ?? tag, String(root, "body") ?? string.Empty, page, exe, size, sum, published);
        }
        catch (JsonException)
        {
            problem = "yanıt okunamadı";
            return null;
        }
    }

    private static bool IsDownload(string url) =>
        url.StartsWith(UpdateSource.DownloadPrefix, StringComparison.Ordinal)
        && Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && !url.Contains("..", StringComparison.Ordinal);

    private static string? String(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}

public static class UpdateVersions
{
    /// <summary>"v1.1.0" or "1.1.0" (a fourth part is allowed); anything else is not a version.</summary>
    public static bool TryParse(string? text, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var t = text.Trim();
        if (t.StartsWith('v') || t.StartsWith('V'))
        {
            t = t[1..];
        }

        var plus = t.IndexOfAny(['+', '-']);
        if (plus >= 0)
        {
            return false; // pre-release / build suffixes are never offered
        }

        if (!Version.TryParse(t, out var parsed) || parsed.Build < 0)
        {
            return false;
        }

        version = Normalize(parsed);
        return true;
    }

    /// <summary>Three parts, so 1.1.0 and 1.1.0.0 compare equal.</summary>
    public static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    public static string Format(Version v) => v.Revision > 0 ? v.ToString(4) : v.ToString(3);
}
