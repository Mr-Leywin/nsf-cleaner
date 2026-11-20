using DiscCleaner.Core.Config;
using DiscCleaner.Tests.TestSupport;

namespace DiscCleaner.Tests.Config;

public class AppPathsTests
{
    [Fact]
    public void Default_root_is_resolved_from_the_users_local_app_data()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        var paths = AppPaths.CreateDefault();

        Assert.Equal(
            Path.Combine(localAppData, AppPaths.AppFolderName),
            paths.RootDirectory,
            ignoreCase: true);
    }

    [Fact]
    public void All_data_locations_live_under_the_root()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path);
        var rootWithSeparator = paths.RootDirectory + Path.DirectorySeparatorChar;

        Assert.All(
            [paths.SettingsFile, paths.HistoryDirectory, paths.LogDirectory],
            location => Assert.StartsWith(rootWithSeparator, location, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("relative\\folder")]
    [InlineData("C:drive-relative")]
    public void Rejects_roots_that_are_not_absolute(string root)
    {
        Assert.ThrowsAny<ArgumentException>(() => new AppPaths(root));
    }

    [Fact]
    public void EnsureCreated_creates_every_data_directory()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Combine("data"));

        paths.EnsureCreated();

        Assert.True(Directory.Exists(paths.RootDirectory));
        Assert.True(Directory.Exists(paths.HistoryDirectory));
        Assert.True(Directory.Exists(paths.LogDirectory));
    }
}
