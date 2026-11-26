using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace NsfCleaner.Core.Cleanup;

/// <summary>
/// Reads the local target path of a Windows shortcut (<c>.lnk</c>, MS-SHLLINK format) without
/// COM. Only targets recorded as a local path are returned; shell items, network targets and
/// anything ambiguous yield <c>null</c>, so a shortcut is never called broken by guesswork.
/// </summary>
internal static class ShortcutReader
{
    private const int HeaderSize = 0x4C;
    private const uint HasLinkTargetIdList = 0x1;
    private const uint HasLinkInfo = 0x2;
    private const uint ForceNoLinkInfo = 0x100;
    private const uint VolumeIdAndLocalBasePath = 0x1;
    private const uint DriveFixed = 3;
    private const int MaxBytes = 64 * 1024;

    private static readonly Guid ShellLinkClassId = new("00021401-0000-0000-C000-000000000046");

    /// <summary>
    /// Windows stores a target that fits the system ANSI code page (Turkish letters do, on a
    /// Turkish system) in that code page only.
    /// </summary>
    internal static Encoding AnsiEncoding { get; } = CreateAnsiEncoding();

    /// <summary>The target path, or <c>null</c> when it is not a plain path on a fixed disk.</summary>
    public static string? TryReadLocalTarget(string shortcutPath)
    {
        byte[] data;
        try
        {
            using var stream = new FileStream(shortcutPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            data = new byte[Math.Min(stream.Length, MaxBytes)];
            stream.ReadExactly(data);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return TryParseLocalTarget(data);
    }

    public static string? TryParseLocalTarget(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize
            || BinaryPrimitives.ReadUInt32LittleEndian(data) != HeaderSize
            || new Guid(data.Slice(4, 16)) != ShellLinkClassId)
        {
            return null;
        }

        var flags = BinaryPrimitives.ReadUInt32LittleEndian(data[0x14..]);
        var offset = HeaderSize;
        if ((flags & HasLinkTargetIdList) != 0)
        {
            if (data.Length < offset + 2)
            {
                return null;
            }

            offset += 2 + BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
        }

        if ((flags & HasLinkInfo) == 0 || (flags & ForceNoLinkInfo) != 0 || data.Length < offset + 28)
        {
            return null;
        }

        var info = data[offset..];
        var infoSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(info);
        var infoHeaderSize = BinaryPrimitives.ReadUInt32LittleEndian(info[4..]);
        var infoFlags = BinaryPrimitives.ReadUInt32LittleEndian(info[8..]);
        if (infoSize > info.Length || infoSize < 28 || (infoFlags & VolumeIdAndLocalBasePath) == 0)
        {
            return null;
        }

        info = info[..infoSize];
        var volumeIdOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(info[12..]);
        if (volumeIdOffset + 8 > info.Length || BinaryPrimitives.ReadUInt32LittleEndian(info[(volumeIdOffset + 4)..]) != DriveFixed)
        {
            return null; // removable, optical, network or unknown media: cannot judge
        }

        string? basePath, suffix;
        if (infoHeaderSize >= 0x24)
        {
            basePath = ReadUnicode(info, (int)BinaryPrimitives.ReadUInt32LittleEndian(info[28..]));
            suffix = ReadUnicode(info, (int)BinaryPrimitives.ReadUInt32LittleEndian(info[32..]));
        }
        else
        {
            // ANSI strings use the code page of the machine that saved them: shortcuts in the Start
            // menu, on the desktop and in Recent are written on this machine.
            basePath = ReadAnsi(info, (int)BinaryPrimitives.ReadUInt32LittleEndian(info[16..]));
            suffix = ReadAnsi(info, (int)BinaryPrimitives.ReadUInt32LittleEndian(info[24..]));
        }

        if (basePath is null || suffix is null || basePath.Length < 3 || basePath[1] != ':')
        {
            return null;
        }

        return suffix.Length == 0 ? basePath : Path.Join(basePath, suffix);
    }

    private static string? ReadUnicode(ReadOnlySpan<byte> info, int offset)
    {
        if (offset <= 0 || offset >= info.Length)
        {
            return offset == 0 ? string.Empty : null;
        }

        var span = info[offset..];
        var length = 0;
        while (length + 1 < span.Length && (span[length] != 0 || span[length + 1] != 0))
        {
            length += 2;
        }

        return length + 1 < span.Length ? Encoding.Unicode.GetString(span[..length]) : null;
    }

    private static string? ReadAnsi(ReadOnlySpan<byte> info, int offset)
    {
        if (offset <= 0 || offset >= info.Length)
        {
            return offset == 0 ? string.Empty : null;
        }

        var span = info[offset..];
        var end = span.IndexOf((byte)0);
        return end < 0 ? null : AnsiEncoding.GetString(span[..end]);
    }

    private static Encoding CreateAnsiEncoding()
    {
        try
        {
            var codePage = (int)GetACP();
            return codePage == Encoding.UTF8.CodePage
                ? Encoding.UTF8
                : CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? Encoding.Latin1;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return Encoding.Latin1;
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetACP();
}
