using DiscCleaner.Core.Paths;

namespace DiscCleaner.Tests.TestSupport;

/// <summary>
/// An isolated, uniquely named directory under <c>%TEMP%\DiscCleaner.Tests</c>.
/// Every file-system test works only inside such a directory, never on real data.
/// Disposal removes the tree without ever following junctions or symbolic links,
/// so a link that points outside the directory cannot cause collateral deletion.
/// </summary>
public sealed class TempDirectory : IDisposable
{
    private static readonly EnumerationOptions AllEntries = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
    };

    public TempDirectory()
    {
        var raw = System.IO.Path.Combine(TempRoot, "DiscCleaner.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(raw);
        Path = raw;
    }

    /// <summary>%TEMP% in canonical long-name form (it is often reported with 8.3 short names).</summary>
    public static string TempRoot { get; } = PathResolver.ExpandShortNames(PathNormalizer.Normalize(System.IO.Path.GetTempPath()));

    public string Path { get; }

    /// <summary>Combines <see cref="Path"/> with the given relative parts.</summary>
    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    /// <summary>Creates a file (and its parent folders) with the given content.</summary>
    public string CreateFile(string relativePath, string content = "")
    {
        var fullPath = Combine(relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
        return fullPath;
    }

    public void Dispose()
    {
        try
        {
            var root = new DirectoryInfo(Path);
            if (root.Exists)
            {
                DeleteTree(root);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a leftover folder in %TEMP% must not fail a test.
        }
    }

    private static void DeleteTree(DirectoryInfo directory)
    {
        foreach (var entry in directory.EnumerateFileSystemInfos("*", AllEntries))
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                // Junction or symlink: remove the link itself, never its target.
                entry.Delete();
                continue;
            }

            if (entry is DirectoryInfo subdirectory)
            {
                DeleteTree(subdirectory);
            }
            else
            {
                entry.Attributes = FileAttributes.Normal;
                entry.Delete();
            }
        }

        directory.Attributes = FileAttributes.Directory;
        directory.Delete();
    }
}
