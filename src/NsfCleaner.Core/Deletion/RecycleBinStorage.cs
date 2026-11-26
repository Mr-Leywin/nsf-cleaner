using System.Runtime.InteropServices;
using System.Security.Principal;
using NsfCleaner.Core.Paths;

namespace NsfCleaner.Core.Deletion;

/// <summary>Where a volume's Recycle Bin keeps the current user's deleted items.</summary>
public interface IRecycleBinStorage
{
    /// <summary>
    /// The current user's Recycle Bin folder on the volume (<c>X:\$Recycle.Bin\&lt;SID&gt;</c>),
    /// or <c>null</c> when the volume has none.
    /// </summary>
    string? UserBinFolder(string volumeRoot);

    /// <summary>Tells Explorer the bin changed, so its icon and window catch up.</summary>
    void Changed(string volumeRoot);
}

/// <summary>The real Recycle Bin folders of the signed-in user.</summary>
public sealed class WindowsRecycleBinStorage : IRecycleBinStorage
{
    private const string BinFolderName = "$Recycle.Bin";

    public string? UserBinFolder(string volumeRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(volumeRoot);
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User?.Value is not { } sid)
        {
            return null;
        }

        // An elevated process runs as the same user, so this is the same bin Explorer shows.
        var root = Path.GetPathRoot(volumeRoot) ?? volumeRoot;
        var bin = Path.Join(root, BinFolderName);
        var folder = Path.Join(bin, sid);
        return IsPlainFolder(bin) && IsPlainFolder(folder) ? folder : null;
    }

    public void Changed(string volumeRoot) => SHUpdateRecycleBinIcon();

    /// <summary>Exists and is a real folder, not a junction or symbolic link to somewhere else.</summary>
    private static bool IsPlainFolder(string path)
    {
        try
        {
            return Directory.Exists(PathResolver.ToExtendedPath(path)) && PathResolver.IsLink(path, isDirectory: true) == false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern void SHUpdateRecycleBinIcon();
}

/// <summary>What emptying a Recycle Bin folder did.</summary>
/// <param name="ItemsRemoved">Deleted items gone for good (data and record).</param>
/// <param name="ItemsLeft">Items still in the bin (in use, access denied, or not reached before a stop).</param>
internal readonly record struct BinEmptying(int ItemsRemoved, int ItemsLeft, long Files, long Bytes, List<CleanupFailure> Failures, bool Cancelled);

/// <summary>
/// Empties one user's Recycle Bin folder item by item, instead of the shell's all-or-nothing
/// <c>SHEmptyRecycleBin</c> (one call, no progress, no way to stop: a bin of 40 GB kept the
/// cleanup at "0 öğe" until Windows was done). Each deleted item is a pair: <c>$R…</c> holds the
/// data (a file or a whole folder), <c>$I…</c> its record (original name, size, date). The data
/// goes first and the record only once the data is entirely gone, so a stop, a file in use or a
/// denied access leaves complete, visible entries behind and never invisible leftovers. Links
/// inside are removed, never followed. Anything else in the folder (<c>desktop.ini</c>, data
/// without a record, which may belong to a recycle in progress) is left alone.
/// </summary>
internal static class RecycleBinFolder
{
    private const string RecordPrefix = "$I";
    private const string DataPrefix = "$R";

    public static BinEmptying Empty(string folder, CancellationToken cancellationToken, ItemProgress progress)
    {
        var failures = new List<CleanupFailure>();
        var entries = FileDeleter.List(folder, failures);
        var byName = entries.ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);
        var records = entries
            .Where(e => !e.IsDirectory && e.Name.Length > RecordPrefix.Length && e.Name.StartsWith(RecordPrefix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        long files = 0, bytes = 0;
        int removed = 0, left = 0;
        var cancelled = false;
        foreach (var record in records)
        {
            if (cancelled || cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                left++;
                continue;
            }

            var dataName = DataPrefix + record.Name[RecordPrefix.Length..];
            var dataGone = true;
            if (byName.TryGetValue(dataName, out var data))
            {
                var dataPath = Path.Join(folder, dataName);
                if (data.IsDirectory && !data.IsReparsePoint)
                {
                    var tree = FileDeleter.DeleteTree(dataPath, cancellationToken, progress);
                    files += tree.Files;
                    bytes += tree.Bytes;
                    failures.AddRange(tree.Failures);
                    cancelled = tree.Cancelled;
                    dataGone = !tree.Cancelled && !Directory.Exists(PathResolver.ToExtendedPath(dataPath));
                }
                else if (data.IsDirectory)
                {
                    // A recycled junction or folder link: the link goes, its target is untouched.
                    FileDeleter.Try(dataPath, () => FileDeleter.DeleteDirectoryEntry(dataPath), failures);
                    dataGone = !Directory.Exists(PathResolver.ToExtendedPath(dataPath));
                }
                else
                {
                    if (FileDeleter.Try(dataPath, () => FileDeleter.DeleteFile(dataPath), failures))
                    {
                        var length = data.IsReparsePoint ? 0 : data.Length;
                        files++;
                        bytes += length;
                        progress.Add(1, length);
                    }

                    dataGone = !File.Exists(PathResolver.ToExtendedPath(dataPath));
                }
            }

            var recordPath = Path.Join(folder, record.Name);
            if (dataGone)
            {
                FileDeleter.Try(recordPath, () => FileDeleter.DeleteFile(recordPath), failures);
            }

            if (dataGone && !File.Exists(PathResolver.ToExtendedPath(recordPath)))
            {
                removed++;
            }
            else
            {
                left++;
            }
        }

        return new BinEmptying(removed, left, files, bytes, failures, cancelled);
    }
}
