using NsfCleaner.Core.Paths;
using NsfCleaner.Core.Scanning;

namespace NsfCleaner.Core.Deletion;

/// <summary>What a folder walk found: sizes, and whether a Git repository is inside.</summary>
internal readonly record struct FolderMeasure(long Files, long Bytes, bool ContainsGitRepository, int UnreadableFolders);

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

    /// <summary>Deletes a folder and everything in it. Returns what was removed and what could not be.</summary>
    public static (long Files, long Bytes, List<CleanupFailure> Failures) DeleteTree(string folder, CancellationToken cancellationToken)
    {
        long files = 0, bytes = 0;
        var failures = new List<CleanupFailure>();
        var pending = new Stack<(string Path, bool Listed)>();
        pending.Push((folder, false));

        while (pending.TryPop(out var item))
        {
            cancellationToken.ThrowIfCancellationRequested();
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

                if (Try(path, () => DeleteFile(path), failures))
                {
                    files++;
                    bytes += entry.IsReparsePoint ? 0 : entry.Length;
                }
            }
        }

        return (files, bytes, failures);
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
}
