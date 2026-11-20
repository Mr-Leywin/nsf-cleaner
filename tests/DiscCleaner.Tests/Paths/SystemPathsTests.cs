using DiscCleaner.Core.Config;
using DiscCleaner.Core.Paths;

namespace DiscCleaner.Tests.Paths;

/// <summary>Read-only checks against the machine running the tests.</summary>
public class SystemPathsTests
{
    [Fact]
    public void Detects_the_core_locations_of_this_machine_in_long_name_form()
    {
        var paths = SystemPaths.Detect(AppPaths.CreateDefault());

        string?[] required =
        [
            paths.WindowsDirectory, paths.ProgramFiles, paths.ProgramData, paths.UsersRoot,
            paths.UserProfile, paths.LocalAppData, paths.RoamingAppData, paths.Temp,
            paths.Documents, paths.Downloads,
        ];

        Assert.All(required, path =>
        {
            Assert.NotNull(path);
            Assert.True(Directory.Exists(path), path);
            Assert.DoesNotContain('~', path);
        });
    }

    [Fact]
    public void Users_root_is_the_parent_of_the_profile()
    {
        var paths = SystemPaths.Detect(AppPaths.CreateDefault());

        Assert.Equal(Path.GetDirectoryName(paths.UserProfile), paths.UsersRoot, ignoreCase: true);
    }
}
