using System.IO.Enumeration;

namespace DiscCleaner.Core.Scanning;

/// <summary>One entry of a folder listing, copied out of the enumeration buffer.</summary>
internal readonly record struct RawEntry(
    string Name,
    FileAttributes Attributes,
    long Length,
    DateTime CreationTimeUtc,
    DateTime LastWriteTimeUtc,
    DateTime LastAccessTimeUtc)
{
    public bool IsDirectory => (Attributes & FileAttributes.Directory) != 0;

    public bool IsReparsePoint => (Attributes & FileAttributes.ReparsePoint) != 0;
}

/// <summary>
/// Lists a single folder (no recursion). Win32 errors are recorded instead of thrown:
/// thousands of access-denied folders on a system drive would otherwise cost thousands of
/// exceptions. Entries read before an error are kept.
/// </summary>
internal sealed class DirectoryEntryEnumerator(string directory, EnumerationOptions options)
    : FileSystemEnumerator<RawEntry>(directory, options)
{
    public static readonly EnumerationOptions Options = new()
    {
        AttributesToSkip = 0, // hidden and system entries take space too
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
        BufferSize = 64 * 1024,
    };

    /// <summary>Win32 error that ended the listing, or 0.</summary>
    public int ErrorCode { get; private set; }

    // Called from the base constructor too (when the folder cannot be opened).
    protected override bool ContinueOnError(int error)
    {
        ErrorCode = error;
        return true;
    }

    protected override RawEntry TransformEntry(ref FileSystemEntry entry) => new(
        entry.FileName.ToString(),
        entry.Attributes,
        entry.Length,
        entry.CreationTimeUtc.UtcDateTime,
        entry.LastWriteTimeUtc.UtcDateTime,
        entry.LastAccessTimeUtc.UtcDateTime);
}
