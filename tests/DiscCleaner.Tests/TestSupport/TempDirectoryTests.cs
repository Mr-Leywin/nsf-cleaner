namespace DiscCleaner.Tests.TestSupport;

/// <summary>
/// The mock-directory helper is the safety net for every later deletion test,
/// so its own cleanup behaviour is verified first.
/// </summary>
public class TempDirectoryTests
{
    [Fact]
    public void Is_created_under_the_temp_folder()
    {
        using var temp = new TempDirectory();

        Assert.True(Directory.Exists(temp.Path));
        Assert.StartsWith(TempDirectory.TempRoot + Path.DirectorySeparatorChar, temp.Path, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Dispose_removes_nested_and_read_only_files()
    {
        var temp = new TempDirectory();
        var file = temp.CreateFile(Path.Combine("a", "b", "read-only.txt"), "x");
        File.SetAttributes(file, FileAttributes.ReadOnly | FileAttributes.Hidden);

        temp.Dispose();

        Assert.False(Directory.Exists(temp.Path));
    }

    [Fact]
    public void Dispose_removes_junctions_without_touching_their_targets()
    {
        using var outside = new TempDirectory();
        var sentinel = outside.CreateFile("keep-me.txt", "must survive");

        var temp = new TempDirectory();
        var link = temp.Combine("link-to-outside");
        Junction.Create(link, outside.Path);
        Assert.True(File.Exists(Path.Combine(link, "keep-me.txt")));

        temp.Dispose();

        Assert.False(Directory.Exists(temp.Path));
        Assert.True(File.Exists(sentinel));
    }
}
