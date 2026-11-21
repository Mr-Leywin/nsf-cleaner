namespace DiscCleaner.Core.Scanning;

/// <summary>A file found by the scanner, as streamed to an <see cref="IScanObserver"/>.</summary>
public readonly struct ScannedFile
{
    // FILE_ATTRIBUTE_OFFLINE | FILE_ATTRIBUTE_RECALL_ON_OPEN | FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS
    private const int CloudOnlyAttributes = 0x1000 | 0x4_0000 | 0x40_0000;

    public ScannedFile(
        FolderNode folder,
        string directoryPath,
        string name,
        long length,
        FileAttributes attributes,
        DateTime creationTimeUtc,
        DateTime lastWriteTimeUtc,
        DateTime lastAccessTimeUtc)
    {
        Folder = folder;
        DirectoryPath = directoryPath;
        Name = name;
        Length = length;
        Attributes = attributes;
        CreationTimeUtc = creationTimeUtc;
        LastWriteTimeUtc = lastWriteTimeUtc;
        LastAccessTimeUtc = lastAccessTimeUtc;
    }

    /// <summary>The folder that contains the file.</summary>
    public FolderNode Folder { get; }

    /// <summary>Full path of the containing folder.</summary>
    public string DirectoryPath { get; }

    public string Name { get; }

    /// <summary>Logical size in bytes.</summary>
    public long Length { get; }

    public FileAttributes Attributes { get; }

    public DateTime CreationTimeUtc { get; }

    public DateTime LastWriteTimeUtc { get; }

    /// <summary>Last access time. Windows updates it lazily (or not at all when disabled).</summary>
    public DateTime LastAccessTimeUtc { get; }

    public string FullPath => Path.Join(DirectoryPath, Name);

    /// <summary>Extension including the dot, e.g. <c>.zip</c>; empty when there is none.</summary>
    public string Extension => Path.GetExtension(Name);

    /// <summary>Content lives only in the cloud (OneDrive "files on demand" and similar).</summary>
    public bool IsCloudPlaceholder => ((int)Attributes & CloudOnlyAttributes) != 0;

    /// <summary>Symbolic link or other reparse point (cloud placeholder, app alias...).</summary>
    public bool IsReparsePoint => Attributes.HasFlag(FileAttributes.ReparsePoint);

    /// <summary>Bytes the file occupies on this disk (zero for cloud-only placeholders).</summary>
    public long SizeOnDisk => IsCloudPlaceholder ? 0 : Length;

    public override string ToString() => FullPath;
}
