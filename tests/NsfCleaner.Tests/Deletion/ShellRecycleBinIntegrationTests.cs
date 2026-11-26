using System.Buffers.Binary;
using System.Security.Principal;
using System.Text;
using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Deletion;
using NsfCleaner.Tests.TestSupport;

namespace NsfCleaner.Tests.Deletion;

/// <summary>
/// Opt-in check of the real Windows Recycle Bin path (IFileOperation over COM). A uniquely named
/// temp file is recycled, found in the Recycle Bin through its <c>$I</c> record, and then only
/// that item is removed again. Other Recycle Bin items are never touched; the bin is never emptied.
/// Run: dotnet test --project tests/NsfCleaner.Tests --filter-method "*Real_recycle_bin*" --explicit only
/// </summary>
public class ShellRecycleBinIntegrationTests
{
    [Fact(Explicit = true)]
    public void Real_recycle_bin_receives_the_file_and_the_test_removes_only_its_own_item()
    {
        using var temp = new TempDirectory();
        var name = $"NsfCleaner-recycle-test-{Guid.NewGuid():N}.txt";
        var path = temp.CreateFile(name, "NSF Cleaner recycle test");
        var folder = temp.Combine($"NsfCleaner-recycle-folder-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "inside.txt"), "x");
        var root = Path.GetPathRoot(path)!;
        var before = new ShellRecycleBinInfo().Query(root)?.Items ?? 0;

        var outcomes = new ShellRecycleBin().Recycle([path, folder], TestContext.Current.CancellationToken);
        try
        {
            Assert.All(outcomes, o => Assert.Equal(RecycleStatus.Recycled, o.Status));
            Assert.False(File.Exists(path));
            Assert.False(Directory.Exists(folder));
            Assert.True((new ShellRecycleBinInfo().Query(root)?.Items ?? 0) >= before + 2);
        }
        finally
        {
            var removed = RemoveOwnItems(root, [path, folder]);
            Assert.Equal(2, removed);
        }
    }

    /// <summary>Deletes the $I/$R pairs whose recorded original path is one of ours, and nothing else.</summary>
    private static int RemoveOwnItems(string root, string[] originalPaths)
    {
        var sid = WindowsIdentity.GetCurrent().User!.Value;
        var bin = Path.Combine(root, "$Recycle.Bin", sid);
        var removed = 0;
        foreach (var info in Directory.EnumerateFiles(bin, "$I*"))
        {
            var original = ReadOriginalPath(info);
            if (original is null || !originalPaths.Contains(original, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var data = Path.Combine(bin, "$R" + Path.GetFileName(info)[2..]);
            if (Directory.Exists(data))
            {
                Directory.Delete(data, recursive: true);
            }
            else if (File.Exists(data))
            {
                File.Delete(data);
            }

            File.Delete(info);
            removed++;
        }

        return removed;
    }

    /// <summary>$I record (version 2): version, size, deletion time, name length, UTF-16 original path.</summary>
    private static string? ReadOriginalPath(string infoFile)
    {
        var bytes = File.ReadAllBytes(infoFile);
        if (bytes.Length < 28 || BinaryPrimitives.ReadInt64LittleEndian(bytes) != 2)
        {
            return null;
        }

        var characters = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(24));
        var length = Math.Min(characters * 2, bytes.Length - 28);
        return Encoding.Unicode.GetString(bytes, 28, length).TrimEnd('\0');
    }
}
