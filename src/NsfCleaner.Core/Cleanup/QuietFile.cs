using System.Text;
using Microsoft.Win32.SafeHandles;
using NsfCleaner.Core.Interop;
using NsfCleaner.Core.Paths;

namespace NsfCleaner.Core.Cleanup;

/// <summary>
/// Reads files without leaving traces: links are never followed and the file's last-access
/// time does not change (so analysing a disk does not make old files look recently used).
/// </summary>
internal static class QuietFile
{
    /// <summary>
    /// Opens a regular file read-only. <c>null</c> for missing files, folders, links and
    /// anything that cannot be opened.
    /// </summary>
    public static SafeFileHandle? Open(string path, out NativeMethods.ByHandleFileInformation info)
    {
        info = default;
        var extended = PathResolver.ToExtendedPath(path);
        const uint flags = NativeMethods.FileFlagSequentialScan | NativeMethods.FileFlagOpenReparsePoint;

        // Changing the access-time behaviour of the handle needs FILE_WRITE_ATTRIBUTES; without
        // it (read-only share, restrictive ACL) the file is still read, just without that nicety.
        var handle = NativeMethods.CreateFileW(extended, NativeMethods.GenericRead | NativeMethods.FileWriteAttributes, NativeMethods.FileShareAll, IntPtr.Zero, NativeMethods.OpenExisting, flags, IntPtr.Zero);
        var preserveAccessTime = !handle.IsInvalid;
        if (!preserveAccessTime)
        {
            handle.Dispose();
            handle = NativeMethods.CreateFileW(extended, NativeMethods.GenericRead, NativeMethods.FileShareAll, IntPtr.Zero, NativeMethods.OpenExisting, flags, IntPtr.Zero);
        }

        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }

        if (preserveAccessTime)
        {
            var keep = -1L;
            NativeMethods.SetFileTime(handle, IntPtr.Zero, ref keep, IntPtr.Zero);
        }

        if (!NativeMethods.GetFileInformationByHandle(handle, out info)
            || (info.FileAttributes & (uint)(FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
        {
            handle.Dispose();
            return null;
        }

        return handle;
    }

    /// <summary>The first <paramref name="maxBytes"/> bytes (fewer for a shorter file), or <c>null</c>.</summary>
    public static byte[]? ReadPrefix(string path, int maxBytes)
    {
        using var handle = Open(path, out var info);
        if (handle is null)
        {
            return null;
        }

        try
        {
            var size = ((long)info.FileSizeHigh << 32) | info.FileSizeLow;
            var buffer = new byte[(int)Math.Min(size, maxBytes)];
            using var stream = new FileStream(handle, FileAccess.Read, bufferSize: 0);
            stream.ReadExactly(buffer);
            return buffer;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Text lines of a small file (encoding detected from its BOM, UTF-8 otherwise), or <c>null</c>.</summary>
    public static string[]? ReadAllLines(string path, int maxBytes = 1024 * 1024)
    {
        var bytes = ReadPrefix(path, maxBytes);
        if (bytes is null)
        {
            return null;
        }

        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            lines.Add(line);
        }

        return [.. lines];
    }
}
