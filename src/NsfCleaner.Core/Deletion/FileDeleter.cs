using NsfCleaner.Core.Paths;
using NsfCleaner.Core.Scanning;

namespace NsfCleaner.Core.Deletion;

/// <summary>What a folder walk found: sizes, and whether a Git repository is inside.</summary>
internal readonly record struct FolderMeasure(long Files, long Bytes, bool ContainsGitRepository, int UnreadableFolders);

/// <summary>What a tree deletion removed, what it could not, and whether a stop request ended it early.</summary>
internal readonly record struct TreeDeletion(long Files, long Bytes, List<CleanupFailure> Failures, bool Cancelled);

/// <summary>
/// Counts what is removed inside one cleanup item and passes it on: at once for the first file,
/// then at most ten times a second (a Recycle Bin can hold hundreds of thousands of files).
/// </summary>
internal sealed class ItemProgress(Action<long, long>? report)
{
    private static readonly long Interval = System.Diagnostics.Stopwatch.Frequency / 10;
    private long _lastReport = long.MinValue;

    public long Files { get; private set; }

    public long Bytes { get; private set; }

    public void Add(long files, long bytes)
    {
        Files += files;
        Bytes += bytes;
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (report is not null && (_lastReport == long.MinValue || now - _lastReport >= Interval))
        {
            _lastReport = now;
            report(Files, Bytes);
        }
    }
}

/// <summary>
/// Permanent deletion that never follows a link: a junction or symbolic link inside a folder
/// is removed itself, its target is untouched. Works beyond MAX_PATH and on read-only items.
/// </summary>
internal static class FileDeleter
{
    public static void DeleteFile(string path)
    {
        var extended = PathResolver.ToExtendedPath(path);
        var attributes = File.GetAttributes(extended);
        if (attributes.HasFlag(FileAttributes.ReadOnly))
        {
            File.SetAttributes(extended, attributes & ~FileAttributes.ReadOnly);
        }

        File.Delete(extended);
    }

    /// <summary>Removes an empty folder, or a folder link (junction/symlink) without touching its target.</summary>
    public static void DeleteDirectoryEntry(string path)
    {
        var extended = PathResolver.ToExtendedPath(path);
        var attributes = File.GetAttributes(extended);
        if (attributes.HasFlag(FileAttributes.ReadOnly))
        {
            File.SetAttributes(extended, attributes & ~FileAttributes.ReadOnly);
        }

        Directory.Delete(extended, recursive: false);
    }

    /// <summary>
    /// Deletes a folder and everything in it. Returns what was removed and what could not be.
    /// A stop request is honoured between two files: the walk ends there (<see cref="TreeDeletion.Cancelled"/>)
    /// and what is left stays in place.
    /// </summary>
    public static TreeDeletion DeleteTree(string folder, CancellationToken cancellationToken, ItemProgress? progress = null)
    {
        long files = 0, bytes = 0;
        var failures = new List<CleanupFailure>();
        var pending = new Stack<(string Path, bool Listed)>();
        pending.Push((folder, false));

        while (pending.TryPop(out var item))
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return new TreeDeletion(files, bytes, failures, Cancelled: true);
            }

            if (item.Listed)
            {
                Try(item.Path, () => DeleteDirectoryEntry(item.Path), failures);
                continue;
            }

            pending.Push((item.Path, true));
            foreach (var entry in List(item.Path, failures))
            {
                var path = Path.Join(item.Path, entry.Name);
                if (entry.IsDirectory)
                {
                    if (entry.IsReparsePoint)
                    {
                        Try(path, () => DeleteDirectoryEntry(path), failures); // the link only
                    }
                    else
                    {
                        pending.Push((path, false));
                    }

                    continue;
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    return new TreeDeletion(files, bytes, failures, Cancelled: true);
                }

                if (Try(path, () => DeleteFile(path), failures))
                {
                    var length = entry.IsReparsePoint ? 0 : entry.Length;
                    files++;
                    bytes += length;
                    progress?.Add(1, length);
                }
            }
        }

        return new TreeDeletion(files, bytes, failures, Cancelled: false);
    }

    /// <summary>Counts a folder's files and bytes without following links, and notices a .git inside.</summary>
    public static FolderMeasure Measure(string folder, CancellationToken cancellationToken)
    {
        long files = 0, bytes = 0;
        var git = false;
        var unreadable = 0;
        var pending = new Stack<string>();
        pending.Push(folder);

        while (pending.TryPop(out var current))
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var enumerator = new DirectoryEntryEnumerator(PathResolver.ToExtendedPath(current), DirectoryEntryEnumerator.Options);
            while (enumerator.MoveNext())
            {
                var entry = enumerator.Current;
                git |= entry.Name.Equals(".git", StringComparison.OrdinalIgnoreCase);
                if (entry.IsDirectory)
                {
                    if (!entry.IsReparsePoint)
                    {
                        pending.Push(Path.Join(current, entry.Name));
                    }
                }
                else
                {
                    files++;
                    bytes += entry.IsReparsePoint ? 0 : entry.Length;
                }
            }

            unreadable += enumerator.ErrorCode == 0 ? 0 : 1;
        }

        return new FolderMeasure(files, bytes, git, unreadable);
    }

    /// <summary>Entries of one folder (no recursion); a listing error is recorded as a failure.</summary>
    public static List<RawEntry> List(string folder, List<CleanupFailure> failures)
    {
        var entries = new List<RawEntry>();
        using var enumerator = new DirectoryEntryEnumerator(PathResolver.ToExtendedPath(folder), DirectoryEntryEnumerator.Options);
        while (enumerator.MoveNext())
        {
            entries.Add(enumerator.Current);
        }

        if (enumerator.ErrorCode != 0)
        {
            failures.Add(new CleanupFailure(folder, Describe(new System.ComponentModel.Win32Exception(enumerator.ErrorCode))));
        }

        return entries;
    }

    public static bool Try(string path, Action action, List<CleanupFailure> failures)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return false; // already gone
            }

            failures.Add(new CleanupFailure(path, Describe(ex)));
            return false;
        }
    }

    /// <summary>Short Turkish explanation of a file-system error.</summary>
    public static string Describe(Exception exception) => (exception.HResult & 0xFFFF) switch
    {
        32 or 33 => "Dosya başka bir program tarafından kullanılıyor.",
        5 => "Erişim reddedildi (yönetici izni gerekebilir).",
        145 => "Klasör boş değil.",
        206 => "Yol çok uzun.",
        _ when exception is UnauthorizedAccessException => "Erişim reddedildi (yönetici izni gerekebilir).",
        _ => exception.Message,
    };

    /// <summary>
    /// Short Turkish explanation of a shell file-operation result. The copy engine's own codes
    /// (0x8027xxxx) have no system message, so without this the user would read a bare number.
    /// </summary>
    public static string DescribeShellResult(int result) => unchecked((uint)result) switch
    {
        0x80270000 or 0x80270001 or 0x80004004 => "İşlem durduruldu.",
        0x80270002 => "Yönetici izni gerekiyor.",
        0x80270021 => "Erişim reddedildi (yönetici izni gerekebilir).",
        0x80270022 => "Hedefe erişim reddedildi.",
        0x80270023 => "Öğe artık yok.",
        0x80270027 => "Dosya başka bir program tarafından kullanılıyor.",
        0x8027001D => "Yol çok uzun.",
        0x80270031 => "Windows öğeyi Geri Dönüşüm Kutusu'na taşıyamadı.",
        0x80270032 or 0x80270033 => "Öğe Geri Dönüşüm Kutusu için çok büyük; yalnızca kalıcı olarak silinebilir.",
        0x80270034 => "Yol Geri Dönüşüm Kutusu için çok uzun.",
        0x80270035 => "Bu sürücüde Geri Dönüşüm Kutusu yok.",
        0x80070005 => "Erişim reddedildi (yönetici izni gerekebilir).",
        0x80070020 or 0x80070021 => "Dosya başka bir program tarafından kullanılıyor.",
        0x80070002 or 0x80070003 => "Öğe artık yok.",
        // A message that only repeats the code ("Exception from HRESULT: 0x…", in any language) says nothing.
        _ => System.Runtime.InteropServices.Marshal.GetExceptionForHR(result)?.Message is { Length: > 0 } message
             && !message.Contains($"{result:X8}", StringComparison.OrdinalIgnoreCase)
            ? message
            : $"Windows hata kodu 0x{result:X8}",
    };
}
