using DiscCleaner.Core.Drives;
using DiscCleaner.Tests.TestSupport;

namespace DiscCleaner.Tests.Drives;

/// <summary>Reads volume information only (size, label, disk type); nothing is scanned.</summary>
public class DriveDetectorTests
{
    [Fact]
    public void Lists_ready_local_volumes_with_the_system_drive_first()
    {
        var drives = new DriveDetector().GetDrives();

        Assert.NotEmpty(drives);
        Assert.True(drives[0].IsSystemDrive);
        Assert.Single(drives, d => d.IsSystemDrive);
        Assert.All(drives, d =>
        {
            Assert.Matches(@"^[A-Z]:\\$", d.Root);
            Assert.True(d.TotalBytes > 0);
            Assert.InRange(d.FreeBytes, 0, d.TotalBytes);
            Assert.Equal(d.TotalBytes - d.FreeBytes, d.UsedBytes);
            Assert.True(d.DriveType is DriveType.Fixed or DriveType.Removable);
        });
    }

    [Fact]
    public void Finds_the_volume_of_a_path()
    {
        using var temp = new TempDirectory();

        var drive = new DriveDetector().GetDrive(temp.Path);

        Assert.NotNull(drive);
        Assert.Equal(Path.GetPathRoot(temp.Path), drive.Root, ignoreCase: true);
    }

    [Theory]
    [InlineData(@"\\server\share\folder")]
    [InlineData(@"relative\path")]
    public void Paths_without_a_drive_letter_have_no_volume(string path) =>
        Assert.Null(new DriveDetector().GetDrive(path));

    [Fact]
    public void Storage_queries_fail_soft_for_bad_input()
    {
        Assert.Equal(default, StorageQuery.Query(@"\\server\share\"));
        Assert.Equal(default, StorageQuery.Query("relative"));
    }
}
