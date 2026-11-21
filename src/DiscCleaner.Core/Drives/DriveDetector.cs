using System.Collections.Concurrent;
using DiscCleaner.Core.Paths;

namespace DiscCleaner.Core.Drives;

/// <summary>
/// Lists the local volumes that can be scanned — whatever the machine has: one SSD,
/// several SSDs and HDDs, USB disks. Network drives and optical drives are left out.
/// </summary>
public sealed class DriveDetector
{
    private readonly ConcurrentDictionary<string, StorageInfo> _storage = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _systemRoot = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));

    /// <summary>Ready fixed and removable volumes, system drive first.</summary>
    public IReadOnlyList<DriveDescriptor> GetDrives()
    {
        var drives = new List<DriveDescriptor>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType is DriveType.Fixed or DriveType.Removable && TryDescribe(drive) is { } descriptor)
            {
                drives.Add(descriptor);
            }
        }

        return drives
            .OrderByDescending(d => d.IsSystemDrive)
            .ThenBy(d => d.Root, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The volume that contains <paramref name="path"/>, or <c>null</c> (network path, not ready...).</summary>
    public DriveDescriptor? GetDrive(string path)
    {
        var root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root) || !PathNormalizer.IsDriveAbsolute(root))
        {
            return null;
        }

        try
        {
            return TryDescribe(new DriveInfo(root));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private DriveDescriptor? TryDescribe(DriveInfo drive)
    {
        try
        {
            if (!drive.IsReady)
            {
                return null; // e.g. empty card reader or a locked BitLocker volume
            }

            var root = drive.RootDirectory.FullName;
            var storage = _storage.GetOrAdd(root, StorageQuery.Query);

            return new DriveDescriptor
            {
                Root = root,
                Label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? null : drive.VolumeLabel,
                FileSystem = drive.DriveFormat,
                DriveType = drive.DriveType,
                TotalBytes = drive.TotalSize,
                FreeBytes = drive.TotalFreeSpace,
                IsSystemDrive = _systemRoot is not null && PathComparison.AreEqual(root, _systemRoot),
                MediaKind = storage.Media,
                BusKind = storage.Bus,
                Model = storage.Model,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
