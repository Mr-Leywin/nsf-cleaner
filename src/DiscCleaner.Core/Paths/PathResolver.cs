using System.Runtime.InteropServices;
using DiscCleaner.Core.Interop;

namespace DiscCleaner.Core.Paths;

internal enum ResolveStatus
{
    Exists,
    NotFound,
    Failed,
}

/// <summary>Outcome of resolving a path to the location it really refers to.</summary>
internal readonly record struct ResolvedPath(ResolveStatus Status, string? FinalPath, FileAttributes Attributes, int ErrorCode = 0)
{
    public bool IsDirectory => Status == ResolveStatus.Exists && Attributes.HasFlag(FileAttributes.Directory);

    public bool IsReparsePoint => Status == ResolveStatus.Exists && Attributes.HasFlag(FileAttributes.ReparsePoint);
}

/// <summary>
/// File-system aware path resolution: 8.3 short names and junction/symlink targets.
/// Inputs must already be canonical (<see cref="PathNormalizer"/>).
/// </summary>
internal static class PathResolver
{
    private const int MaxBufferLength = 32_768;

    /// <summary>Adds the <c>\\?\</c> prefix so Win32 calls work beyond MAX_PATH on every machine.</summary>
    public static string ToExtendedPath(string normalizedPath) =>
        PathNormalizer.IsUnc(normalizedPath)
            ? @"\\?\UNC\" + normalizedPath[2..]
            : @"\\?\" + normalizedPath;

    /// <summary>
    /// Replaces 8.3 short names (<c>PROGRA~1</c>) with long names in the longest existing
    /// part of the path. Missing trailing segments are kept as they are.
    /// </summary>
    public static string ExpandShortNames(string normalizedPath)
    {
        // Every generated short name contains a tilde.
        if (!normalizedPath.Contains('~'))
        {
            return normalizedPath;
        }

        var existing = normalizedPath;
        var missing = new Stack<string>();
        while (!Path.Exists(existing))
        {
            var parent = Path.GetDirectoryName(existing);
            if (parent is null)
            {
                return normalizedPath;
            }

            missing.Push(Path.GetFileName(existing));
            existing = parent;
        }

        var expanded = GetLongPathName(existing) ?? existing;
        foreach (var segment in missing)
        {
            expanded = Path.Join(expanded, segment);
        }

        return expanded;
    }

    /// <summary>
    /// Resolves the location a path really refers to: every junction and symbolic link on
    /// the way (including the item itself) is followed. For a missing item the deepest
    /// existing ancestor is resolved and the remaining segments are appended.
    /// </summary>
    public static ResolvedPath Resolve(string normalizedPath)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(normalizedPath);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return ResolveMissing(normalizedPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ResolvedPath(ResolveStatus.Failed, null, 0, ex.HResult);
        }

        var finalPath = TryGetFinalPath(normalizedPath, out var error);
        if (finalPath is not null)
        {
            return new ResolvedPath(ResolveStatus.Exists, finalPath, attributes);
        }

        // The item exists but could not be opened (in use, access denied...). A link we cannot
        // follow is unsafe; for anything else the resolved parent plus the name is exact.
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            return new ResolvedPath(ResolveStatus.Failed, null, attributes, error);
        }

        var parent = Path.GetDirectoryName(normalizedPath);
        if (parent is null)
        {
            return new ResolvedPath(ResolveStatus.Failed, null, attributes, error);
        }

        var resolvedParent = Resolve(parent);
        return resolvedParent.Status == ResolveStatus.Exists
            ? new ResolvedPath(ResolveStatus.Exists, Path.Join(resolvedParent.FinalPath, Path.GetFileName(normalizedPath)), attributes)
            : new ResolvedPath(ResolveStatus.Failed, null, attributes, error);
    }

    /// <summary>
    /// Is this reparse point a link (junction, symbolic link, volume mount point)? Cloud
    /// folders (OneDrive), deduplicated files and other non-link reparse points are not:
    /// they hold their own contents. <c>null</c> when the reparse data cannot be read.
    /// </summary>
    public static bool? IsLink(string normalizedPath, bool isDirectory)
    {
        try
        {
            var extended = ToExtendedPath(normalizedPath);
            FileSystemInfo info = isDirectory ? new DirectoryInfo(extended) : new FileInfo(extended);
            return info.LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static ResolvedPath ResolveMissing(string normalizedPath)
    {
        var parent = Path.GetDirectoryName(normalizedPath);
        if (parent is null)
        {
            return new ResolvedPath(ResolveStatus.NotFound, normalizedPath, 0);
        }

        var resolvedParent = Resolve(parent);
        return resolvedParent.Status == ResolveStatus.Failed || resolvedParent.FinalPath is null
            ? resolvedParent with { Status = ResolveStatus.Failed }
            : new ResolvedPath(ResolveStatus.NotFound, Path.Join(resolvedParent.FinalPath, Path.GetFileName(normalizedPath)), 0);
    }

    private static string? TryGetFinalPath(string normalizedPath, out int error)
    {
        using var handle = NativeMethods.CreateFileW(
            ToExtendedPath(normalizedPath),
            NativeMethods.FileReadAttributes,
            NativeMethods.FileShareAll,
            IntPtr.Zero,
            NativeMethods.OpenExisting,
            NativeMethods.FileFlagBackupSemantics,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            error = Marshal.GetLastPInvokeError();
            return null;
        }

        var buffer = new char[512];
        while (true)
        {
            var length = NativeMethods.GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
            if (length == 0)
            {
                error = Marshal.GetLastPInvokeError();
                return null;
            }

            if (length < buffer.Length)
            {
                error = 0;
                var raw = new string(buffer, 0, (int)length);
                return PathNormalizer.TryNormalize(raw, out var normalized, out _) ? normalized : null;
            }

            if (buffer.Length >= MaxBufferLength)
            {
                error = 0;
                return null;
            }

            buffer = new char[Math.Min((int)length + 1, MaxBufferLength)];
        }
    }

    private static string? GetLongPathName(string normalizedPath)
    {
        var extended = ToExtendedPath(normalizedPath);
        var buffer = new char[512];
        while (true)
        {
            var length = NativeMethods.GetLongPathNameW(extended, buffer, (uint)buffer.Length);
            if (length == 0)
            {
                return null;
            }

            if (length < buffer.Length)
            {
                var raw = new string(buffer, 0, (int)length);
                return PathNormalizer.TryNormalize(raw, out var normalized, out _) ? normalized : null;
            }

            if (buffer.Length >= MaxBufferLength)
            {
                return null;
            }

            buffer = new char[Math.Min((int)length + 1, MaxBufferLength)];
        }
    }
}
