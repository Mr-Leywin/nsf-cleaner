using System.Buffers;
using System.Collections.Frozen;

namespace DiscCleaner.Core.Paths;

/// <summary>Why a path string was refused by <see cref="PathNormalizer"/>.</summary>
public enum PathRejection
{
    None = 0,
    Empty,
    InvalidCharacters,
    NotFullyQualified,
    AlternateDataStream,
    DevicePath,
}

/// <summary>
/// Turns an arbitrary path string into one canonical, comparable form — or refuses it.
/// String processing only, except that <see cref="Path.GetFullPath(string)"/> itself expands
/// 8.3 short names of items that exist.
/// </summary>
/// <remarks>
/// The canonical form is what Windows itself would open: <c>..</c> and <c>.</c> are
/// collapsed, <c>/</c> becomes <c>\</c>, the <c>\\?\</c> prefix is removed, trailing
/// separators are trimmed and the drive letter is upper-cased. Anything that could make
/// a deletion API act on more or on something else than the literal path — wildcards,
/// alternate data streams, device paths, reserved device names — is rejected outright.
/// </remarks>
public static class PathNormalizer
{
    // Wildcards would let shell delete APIs match many files; the rest are never valid in a path.
    private static readonly SearchValues<char> ForbiddenCharacters = SearchValues.Create("*?\"<>|");

    private static readonly FrozenSet<string> ReservedDeviceNames = new[]
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static bool TryNormalize(string? path, out string normalized, out PathRejection rejection)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            rejection = PathRejection.Empty;
            return false;
        }

        var candidate = path.Replace('/', '\\');

        if (candidate.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            candidate = @"\\" + candidate[8..];
        }
        else if (candidate.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            var rest = candidate[4..];
            if (!IsDriveAbsolute(rest))
            {
                // \\?\Volume{GUID}\, \\?\GLOBALROOT\... address volumes and devices directly.
                rejection = PathRejection.DevicePath;
                return false;
            }

            candidate = rest;
        }
        else if (candidate.StartsWith(@"\\.\", StringComparison.Ordinal) || candidate.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            rejection = PathRejection.DevicePath;
            return false;
        }

        if (candidate.AsSpan().ContainsAny(ForbiddenCharacters) || ContainsControlCharacter(candidate))
        {
            rejection = PathRejection.InvalidCharacters;
            return false;
        }

        if (!Path.IsPathFullyQualified(candidate) || (IsUnc(candidate) && !HasServerAndShare(candidate)))
        {
            rejection = PathRejection.NotFullyQualified;
            return false;
        }

        // Only the drive designator may contain a colon; anything else is an alternate data stream.
        if (candidate.IndexOf(':', IsDriveAbsolute(candidate) ? 2 : 0) >= 0)
        {
            rejection = PathRejection.AlternateDataStream;
            return false;
        }

        string full;
        try
        {
            full = Path.GetFullPath(candidate);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            rejection = PathRejection.InvalidCharacters;
            return false;
        }

        if (full.StartsWith(@"\\.\", StringComparison.Ordinal)
            || full.StartsWith(@"\\?\", StringComparison.Ordinal)
            || ContainsReservedDeviceName(full))
        {
            rejection = PathRejection.DevicePath;
            return false;
        }

        full = Path.TrimEndingDirectorySeparator(full);
        if (char.IsAsciiLetterLower(full[0]) && IsDriveAbsolute(full))
        {
            full = char.ToUpperInvariant(full[0]) + full[1..];
        }

        normalized = full;
        rejection = PathRejection.None;
        return true;
    }

    /// <summary>Normalizes or throws <see cref="ArgumentException"/>.</summary>
    public static string Normalize(string path) =>
        TryNormalize(path, out var normalized, out var rejection)
            ? normalized
            : throw new ArgumentException($"Unsupported path ({rejection}): {path}", nameof(path));

    public static bool IsUnc(string path) => path.StartsWith(@"\\", StringComparison.Ordinal);

    internal static bool IsDriveAbsolute(ReadOnlySpan<char> path) =>
        path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\';

    private static bool HasServerAndShare(string uncPath)
    {
        var parts = uncPath[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2;
    }

    private static bool ContainsControlCharacter(string value)
    {
        foreach (var c in value)
        {
            if (char.IsControl(c))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsReservedDeviceName(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath) ?? string.Empty;
        foreach (var segment in fullPath[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            var dot = segment.IndexOf('.');
            var baseName = (dot >= 0 ? segment[..dot] : segment).TrimEnd(' ');
            if (ReservedDeviceNames.Contains(baseName))
            {
                return true;
            }
        }

        return false;
    }
}
