using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Config;
using NsfCleaner.Core.Exclusions;
using NsfCleaner.Core.Models;
using NsfCleaner.Core.Protection;
using NsfCleaner.Tests.TestSupport;

namespace NsfCleaner.Tests.Cleanup;

public class CleanupComponentTests
{
    // ----- Location rules and the catalog

    [Theory]
    [InlineData(@"C:\U\Local\Google\Chrome\User Data\Default\Cache", @"C:\U\Local\Google\Chrome\User Data\Default\Cache")]
    [InlineData(@"C:\U\Local\Google\Chrome\User Data\Profile 2\Cache\Cache_Data", @"C:\U\Local\Google\Chrome\User Data\Profile 2\Cache")]
    [InlineData(@"C:\U\Local\Google\Chrome\User Data\Default", null)]
    [InlineData(@"C:\U\Local\Google\Chrome\User Data\Default\Extensions", null)]
    public void Anchored_rules_match_their_folder_and_everything_inside(string folder, string? expected)
    {
        var rule = new LocationRule { Id = "r", Category = CleanupCategory.BrowserCache, Level = RiskLevel.Regenerable, Title = "t", Root = @"C:\U\Local\Google\Chrome\User Data", Pattern = ["*", "Cache"] };

        Assert.Equal(expected is not null, rule.TryMatch(folder, out var candidate));
        Assert.Equal(expected ?? string.Empty, candidate);
    }

    [Theory]
    [InlineData(@"D:\SteamLibrary\steamapps\shadercache\730", @"D:\SteamLibrary\steamapps\shadercache")]
    [InlineData(@"C:\Program Files (x86)\Steam\steamapps\shadercache", @"C:\Program Files (x86)\Steam\steamapps\shadercache")]
    [InlineData(@"D:\SteamLibrary\steamapps\common", null)]
    public void Unanchored_rules_match_a_folder_sequence_anywhere(string folder, string? expected)
    {
        var rule = new LocationRule { Id = "r", Category = CleanupCategory.GpuShaderCache, Level = RiskLevel.Regenerable, Title = "t", Anywhere = ["steamapps", "shadercache"] };

        Assert.Equal(expected is not null, rule.TryMatch(folder, out var candidate));
        Assert.Equal(expected ?? string.Empty, candidate);
    }

    [Fact]
    public void Segment_wildcards_match_within_a_name()
    {
        var rule = new LocationRule { Id = "r", Category = CleanupCategory.AppCache, Level = RiskLevel.Regenerable, Title = "t", Root = @"C:\L", Pattern = ["EpicGamesLauncher", "Saved", "webcache*"] };

        Assert.True(rule.TryMatch(@"C:\L\EpicGamesLauncher\Saved\webcache_4430\Cache", out var candidate));
        Assert.Equal(@"C:\L\EpicGamesLauncher\Saved\webcache_4430", candidate);
        Assert.False(rule.TryMatch(@"C:\L\EpicGamesLauncher\Saved\Config", out _));
    }

    [Fact]
    public void Every_cache_the_catalog_offers_is_unlocked_by_the_built_in_exclusions()
    {
        using var mock = new MockSystem();
        var evaluator = new ExclusionEvaluator(BuiltInExclusions.Create(mock.Paths));
        var guard = new ProtectionGuard(mock.Paths);

        foreach (var rule in CleanupCatalog.Create(mock.Paths).Where(r => r.Root is not null))
        {
            var folder = Path.Join(rule.Root, string.Join('\\', rule.Pattern.Select(s => s.Replace("*", "Default"))));
            Assert.True(evaluator.GetDeletionLock(folder, isDirectory: true) is null || evaluator.GetDeletionLock(folder, true)!.Type == ExclusionMatchType.ContainsExcludedItem, $"{rule.Id}: {folder}");
            Assert.False(guard.EvaluateContentsOf(folder).IsProtected, $"{rule.Id}: {folder} is protected");
        }
    }

    [Fact]
    public void Catalog_follows_the_machine_paths_and_never_targets_personal_folders()
    {
        using var mock = new MockSystem();
        var rules = CleanupCatalog.Create(mock.Paths);

        Assert.All(rules.Where(r => r.Root is not null), r => Assert.StartsWith(mock.RootPath, r.Root!, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(rules, r => r.Root is not null && (
            r.Root.StartsWith(mock.Paths.Documents!, StringComparison.OrdinalIgnoreCase)
            || r.Root.StartsWith(mock.Paths.Desktop!, StringComparison.OrdinalIgnoreCase)
            || r.Root.StartsWith(mock.Paths.Pictures!, StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(rules, r => r.Id == "gpu.locallow");
    }

    // ----- Content filters

    [Fact]
    public void Content_filters_combine_age_extension_and_name()
    {
        var now = new DateTime(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);
        var filter = new ContentFilter { MinAge = TimeSpan.FromDays(14), Extensions = [".log"] };
        Assert.True(filter.Matches("app.LOG", now.AddDays(-20), now));
        Assert.False(filter.Matches("app.log", now.AddDays(-3), now));
        Assert.False(filter.Matches("app.txt", now.AddDays(-20), now));

        var names = new ContentFilter { NamePatterns = ["thumbcache_*.db"] };
        Assert.True(names.Matches("thumbcache_256.db", now, now));
        Assert.False(names.Matches("thumbs.db", now, now));
    }

    // ----- Shortcuts

    [Fact]
    public void Shortcut_targets_are_read_from_crafted_files()
    {
        Assert.Equal(@"C:\Tools\app.exe", ShortcutReader.TryParseLocalTarget(ShortcutFile.Build(@"C:\Tools\app.exe")));
        Assert.Equal(@"C:\Araçlar\uygulama.exe", ShortcutReader.TryParseLocalTarget(ShortcutFile.Build(@"C:\Araçlar\uygulama.exe")));
        Assert.Null(ShortcutReader.TryParseLocalTarget(ShortcutFile.Build(@"E:\usb.txt", driveType: 2)));
        Assert.Null(ShortcutReader.TryParseLocalTarget([1, 2, 3]));
        Assert.Null(ShortcutReader.TryParseLocalTarget(new byte[200]));
    }

    [Fact]
    public void Targets_stored_only_in_the_system_code_page_are_read_too()
    {
        Assert.Equal(@"C:\Tools\app.exe", ShortcutReader.TryParseLocalTarget(ShortcutFile.Build(@"C:\Tools\app.exe", unicode: false)));
        Assert.Equal(@"C:\Araçlar\a.exe", ShortcutReader.TryParseLocalTarget(ShortcutFile.Build(@"C:\Araçlar\a.exe", unicode: false)));
    }

    [Fact]
    public void Shortcuts_made_by_Windows_are_read_and_judged_after_the_target_disappears()
    {
        using var temp = new TempDirectory();
        var target = temp.CreateFile(@"Programs\Ünlü uygulama\app.txt", "x");
        var shortcut = temp.Combine("app.lnk");
        Assert.SkipUnless(ShortcutFile.TryCreateWithShell(shortcut, target), "WScript.Shell is not available.");

        Assert.Equal(target, ShortcutReader.TryReadLocalTarget(shortcut), ignoreCase: true);
        File.Delete(target);
        Assert.Equal(target, ShortcutReader.TryReadLocalTarget(shortcut), ignoreCase: true);
    }

    [Fact]
    public void Reading_shortcuts_and_gitignore_files_leaves_their_last_access_time_alone()
    {
        using var temp = new TempDirectory();
        var shortcut = ShortcutFile.Create(temp.Combine("a.lnk"), @"C:\Tools\app.exe");
        var gitignore = temp.CreateFile(".gitignore", "bin/\n");
        var old = DateTime.UtcNow.AddDays(-300);
        File.SetLastAccessTimeUtc(shortcut, old);
        File.SetLastAccessTimeUtc(gitignore, old);

        Assert.NotNull(ShortcutReader.TryReadLocalTarget(shortcut));
        Assert.True(new GitIgnoreEvaluator().IsIgnoredDirectory(temp.Path, temp.Combine("bin")));

        Assert.Equal(old, File.GetLastAccessTimeUtc(shortcut));
        Assert.Equal(old, File.GetLastAccessTimeUtc(gitignore));
    }

    // ----- .gitignore

    [Theory]
    [InlineData("bin/", @"bin", true)]
    [InlineData("bin/", @"src\bin", true)]           // no slash in the middle: any level
    [InlineData("/bin", @"src\bin", false)]          // anchored to the .gitignore folder
    [InlineData("/bin", @"bin", true)]
    [InlineData("src/build", @"src\build", true)]
    [InlineData("src/build", @"lib\src\build", false)]
    [InlineData("**/out", @"a\b\out", true)]
    [InlineData("*.cache", @"x\data.cache", true)]
    [InlineData("Bin", @"bin", true)]               // case-insensitive, as Git on Windows
    [InlineData("build*", @"build-debug", true)]
    [InlineData("[Dd]ebug", @"debug", true)]
    [InlineData("# comment", @"bin", false)]
    [InlineData("generated", @"generated\deep\bin", true)] // inside an ignored folder
    public void Gitignore_patterns_decide_which_folders_Git_ignores(string pattern, string folder, bool ignored)
    {
        using var temp = new TempDirectory();
        File.WriteAllText(temp.Combine(".gitignore"), pattern + "\n");

        Assert.Equal(ignored, new GitIgnoreEvaluator().IsIgnoredDirectory(temp.Path, temp.Combine(folder)));
    }

    [Fact]
    public void Gitignore_negations_and_nested_files_follow_Git_precedence()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(temp.Combine(".gitignore"), "build/\n!tools/build/\n");
        temp.CreateFile(@"web\.gitignore", "dist\n");
        temp.CreateFile(@".git\info\exclude", "scratch\n");
        var git = new GitIgnoreEvaluator();

        Assert.True(git.IsIgnoredDirectory(temp.Path, temp.Combine(@"app\build")));
        Assert.False(git.IsIgnoredDirectory(temp.Path, temp.Combine(@"tools\build")));
        Assert.True(git.IsIgnoredDirectory(temp.Path, temp.Combine(@"web\dist")));
        Assert.False(git.IsIgnoredDirectory(temp.Path, temp.Combine(@"api\dist")));
        Assert.True(git.IsIgnoredDirectory(temp.Path, temp.Combine("scratch")));
        Assert.False(git.IsIgnoredDirectory(temp.Path, temp.Path));
    }

    // ----- Installed software matching

    [Theory]
    [InlineData("Mozilla", true)]          // publisher "Mozilla" / "Mozilla Firefox"
    [InlineData("obs-studio", true)]       // "OBS Studio"
    [InlineData("DiscordPTB", true)]       // contains "Discord"
    [InlineData("BraveSoftware", true)]    // publisher "Brave Software Inc"
    [InlineData("OldGame", false)]
    [InlineData("ab", true)]               // too short to judge: treated as installed
    public void Leftover_folders_are_matched_to_installed_software_generously(string folder, bool owned)
    {
        var ownership = new SoftwareOwnership(["Mozilla Firefox (x64 tr)", "Mozilla", "OBS Studio", "Discord", "Brave Software Inc"]);

        Assert.Equal(owned, ownership.IsOwned(folder));
    }

    // ----- Protection and settings additions

    [Fact]
    public void Contents_of_protected_folders_can_be_cleanable_when_the_folder_itself_is_not()
    {
        using var mock = new MockSystem();
        var guard = new ProtectionGuard(mock.Paths);

        Assert.True(guard.Evaluate(mock.Paths.Temp!).IsProtected);
        Assert.False(guard.EvaluateContentsOf(mock.Paths.Temp!).IsProtected);
        Assert.False(guard.EvaluateContentsOf(mock.At(@"Windows\Prefetch")).IsProtected);
        Assert.True(guard.EvaluateContentsOf(mock.At(@"Windows\System32")).IsProtected);
        Assert.True(guard.EvaluateContentsOf(mock.Paths.UsersRoot!).IsProtected);
        Assert.True(guard.EvaluateContentsOf(@"C:\").IsProtected);
    }

    [Fact]
    public void Stale_file_floor_is_part_of_the_settings_and_is_clamped()
    {
        Assert.Equal(100, AppSettings.Default.Scan.StaleFileMinSizeMb);

        var (settings, issues) = SettingsValidator.Normalize(new AppSettings { Scan = new ScanSettings { StaleFileMinSizeMb = 0 } });

        Assert.Equal(1, settings.Scan.StaleFileMinSizeMb);
        Assert.Contains(issues, i => i.Contains("staleFileMinSizeMb"));
    }
}
