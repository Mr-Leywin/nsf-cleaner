namespace DiscCleaner.Core.Drives;

/// <summary>Solid-state or rotating storage; decides how many folders are read in parallel.</summary>
public enum StorageMediaKind
{
    Unknown,
    Ssd,
    Hdd,
}

/// <summary>How the disk is attached.</summary>
public enum StorageBusKind
{
    Unknown,
    Nvme,
    Sata,
    Ata,
    Usb,
    Scsi,
    Sas,
    Raid,
    StorageSpaces,
    Virtual,
    SdCard,
    Other,
}

/// <summary>A mounted, ready local volume (fixed or removable).</summary>
public sealed record DriveDescriptor
{
    /// <summary>Root directory, e.g. <c>C:\</c>.</summary>
    public required string Root { get; init; }

    public string? Label { get; init; }

    public string? FileSystem { get; init; }

    public DriveType DriveType { get; init; }

    public long TotalBytes { get; init; }

    public long FreeBytes { get; init; }

    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);

    /// <summary>The volume Windows runs from.</summary>
    public bool IsSystemDrive { get; init; }

    public StorageMediaKind MediaKind { get; init; }

    public StorageBusKind BusKind { get; init; }

    /// <summary>Disk model as reported by the device, e.g. "Samsung SSD 980 PRO 1TB".</summary>
    public string? Model { get; init; }
}
