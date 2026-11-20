using DiscCleaner.Core.Exclusions;
using DiscCleaner.Tests.TestSupport;

namespace DiscCleaner.Tests.Exclusions;

public class ExclusionEvaluatorTests
{
    private static ExclusionRule FolderRule(string path, ExclusionMode mode = ExclusionMode.LockDeletion, params string[] allowedSubpaths) =>
        new() { Id = Guid.NewGuid().ToString("N"), Kind = ExclusionKind.Folder, Value = path, Mode = mode, AllowedSubpaths = allowedSubpaths };

    private static ExclusionRule FileRule(string path, ExclusionMode mode = ExclusionMode.LockDeletion) =>
        new() { Id = Guid.NewGuid().ToString("N"), Kind = ExclusionKind.File, Value = path, Mode = mode };

    private static ExclusionRule ExtensionRule(string extension, ExclusionMode mode = ExclusionMode.LockDeletion) =>
        new() { Id = Guid.NewGuid().ToString("N"), Kind = ExclusionKind.Extension, Value = extension, Mode = mode };

    private static readonly ExclusionRule GitRule =
        new() { Id = BuiltInExclusions.GitRepositoriesId, Kind = ExclusionKind.GitRepositories };

    [Theory]
    [InlineData(@"C:\Data\Keep", ExclusionMatchType.Exact)]
    [InlineData(@"C:\Data\Keep\a\b.txt", ExclusionMatchType.Inside)]
    [InlineData(@"C:\Data\Keep2\b.txt", null)]
    [InlineData(@"C:\Data", null)]
    public void Folder_rules_cover_the_folder_and_everything_below(string path, ExclusionMatchType? expected)
    {
        var evaluator = new ExclusionEvaluator([FolderRule(@"C:\Data\Keep")]);

        Assert.Equal(expected, evaluator.Match(path, isDirectory: false)?.Type);
    }

    [Fact]
    public void File_rules_match_only_that_file()
    {
        var evaluator = new ExclusionEvaluator([FileRule(@"C:\Data\notes.txt")]);

        Assert.NotNull(evaluator.Match(@"c:\data\NOTES.txt", isDirectory: false));
        Assert.Null(evaluator.Match(@"C:\Data\notes.txt.bak", isDirectory: false));
    }

    [Theory]
    [InlineData(".psd", @"C:\Art\Poster.PSD", false, true)]
    [InlineData("psd", @"C:\Art\poster.psd", false, true)]
    [InlineData("*.psd", @"C:\Art\poster.psd", false, true)]
    [InlineData(".psd", @"C:\Art\poster.psd.bak", false, false)]
    [InlineData(".psd", @"C:\Art\folder.psd", true, false)]
    [InlineData(".tar.gz", @"C:\Backups\site.tar.gz", false, true)]
    public void Extension_rules_match_file_names_only(string extension, string path, bool isDirectory, bool expected)
    {
        var evaluator = new ExclusionEvaluator([ExtensionRule(extension)]);

        Assert.Equal(expected, evaluator.Match(path, isDirectory) is not null);
    }

    [Fact]
    public void Skip_scan_wins_over_lock_deletion_when_both_match()
    {
        var evaluator = new ExclusionEvaluator(
        [
            FolderRule(@"C:\Media", ExclusionMode.LockDeletion),
            ExtensionRule(".iso", ExclusionMode.SkipScan),
        ]);

        Assert.Equal(ExclusionMode.SkipScan, evaluator.Match(@"C:\Media\disc.iso", isDirectory: false)!.Mode);
        Assert.True(evaluator.ShouldSkipScanning(@"C:\Media\disc.iso", isDirectory: false));
        Assert.False(evaluator.ShouldSkipScanning(@"C:\Media\movie.mkv", isDirectory: false));
        Assert.NotNull(evaluator.GetDeletionLock(@"C:\Media\movie.mkv", isDirectory: false));
    }

    [Fact]
    public void Disabled_rules_are_ignored()
    {
        var evaluator = new ExclusionEvaluator([FolderRule(@"C:\Data") with { IsEnabled = false }]);

        Assert.Null(evaluator.Match(@"C:\Data\x.txt", isDirectory: false));
    }

    [Fact]
    public void Environment_variables_in_rule_paths_are_expanded()
    {
        Environment.SetEnvironmentVariable("DISCCLEANER_TEST_ROOT", @"C:\EnvData");
        var evaluator = new ExclusionEvaluator([FolderRule(@"%DISCCLEANER_TEST_ROOT%\Keep")]);

        Assert.NotNull(evaluator.Match(@"C:\EnvData\Keep\file.txt", isDirectory: false));
    }

    [Theory]
    [InlineData(@"C:\Browser\User Data\Default\Cache\Cache_Data\f_000001", false)]
    [InlineData(@"C:\Browser\User Data\Profile 2\Cache", false)]
    [InlineData(@"C:\Browser\User Data\ShaderCache\data_0", false)]
    [InlineData(@"C:\Browser\User Data\Default\Login Data", true)]
    [InlineData(@"C:\Browser\User Data\Default\Network\Cookies", true)]
    [InlineData(@"C:\Browser\User Data\Default\Extensions\abc\1.0\Cache\x", true)]
    [InlineData(@"C:\Browser\User Data\Local State", true)]
    [InlineData(@"C:\Browser\User Data", true)]
    public void Allowed_subpaths_keep_only_the_caches_of_a_locked_folder_cleanable(string path, bool locked)
    {
        var evaluator = new ExclusionEvaluator([FolderRule(@"C:\Browser\User Data", ExclusionMode.LockDeletion, @"*\Cache", "ShaderCache")]);

        Assert.Equal(locked, evaluator.GetDeletionLock(path, isDirectory: false) is not null);
    }

    [Fact]
    public void Deleting_a_folder_that_contains_an_excluded_item_is_locked()
    {
        var evaluator = new ExclusionEvaluator(
        [
            FolderRule(@"C:\Data\Projects\Keep"),
            FileRule(@"C:\Data\Archive\contract.pdf"),
        ]);

        Assert.Equal(ExclusionMatchType.ContainsExcludedItem, evaluator.GetDeletionLock(@"C:\Data\Projects", isDirectory: true)?.Type);
        Assert.Equal(ExclusionMatchType.ContainsExcludedItem, evaluator.GetDeletionLock(@"C:\Data", isDirectory: true)?.Type);
        Assert.Null(evaluator.GetDeletionLock(@"C:\Data\Other", isDirectory: true));
        Assert.Null(evaluator.Match(@"C:\Data\Projects", isDirectory: true));
    }

    [Fact]
    public void Git_working_trees_are_locked_except_their_build_output()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(@"repo\.git\HEAD", "ref: refs/heads/main");
        temp.CreateFile(@"repo\src\Program.cs");
        temp.CreateFile(@"repo\node_modules\pkg\index.js");
        temp.CreateFile(@"repo\bin\Debug\app.dll");
        temp.CreateFile(@"worktree\.git", "gitdir: ../repo/.git/worktrees/wt");
        temp.CreateFile(@"worktree\src\a.txt");
        temp.CreateFile(@"outside\file.txt");

        var evaluator = new ExclusionEvaluator([GitRule], new GitRepositoryLocator());

        Assert.Equal(ExclusionMatchType.GitRepository, evaluator.Match(temp.Combine(@"repo\src\Program.cs"), false)?.Type);
        Assert.NotNull(evaluator.Match(temp.Combine("repo"), isDirectory: true));
        Assert.NotNull(evaluator.Match(temp.Combine(@"repo\.git\HEAD"), isDirectory: false));
        Assert.NotNull(evaluator.Match(temp.Combine(@"worktree\src\a.txt"), isDirectory: false));
        Assert.Null(evaluator.Match(temp.Combine(@"repo\node_modules\pkg\index.js"), isDirectory: false));
        Assert.Null(evaluator.Match(temp.Combine(@"repo\bin\Debug"), isDirectory: true));
        Assert.Null(evaluator.Match(temp.Combine(@"outside\file.txt"), isDirectory: false));
    }

    [Fact]
    public void Git_rule_is_inactive_without_a_locator()
    {
        using var temp = new TempDirectory();
        temp.CreateFile(@"repo\.git\HEAD");

        var evaluator = new ExclusionEvaluator([GitRule]);

        Assert.Null(evaluator.Match(temp.Combine(@"repo\src\a.cs"), isDirectory: false));
    }

    [Fact]
    public void A_git_repository_at_an_ignored_root_does_not_lock_everything_below_it()
    {
        using var temp = new TempDirectory();
        var home = temp.Combine("home");
        temp.CreateFile(@"home\.git\HEAD");
        temp.CreateFile(@"home\project\.git\HEAD");

        var locator = new GitRepositoryLocator([home]);

        Assert.Null(locator.FindRepositoryRoot(temp.Combine(@"home\AppData\Local\cache.bin")));
        Assert.Equal(temp.Combine(@"home\project"), locator.FindRepositoryRoot(temp.Combine(@"home\project\src\x.cs")), ignoreCase: true);
    }

    [Fact]
    public void Rules_that_cannot_be_compiled_are_reported_not_applied()
    {
        var evaluator = new ExclusionEvaluator([FolderRule("not-absolute"), ExtensionRule("bad ext")]);

        Assert.Equal(2, evaluator.SkippedRules.Count);
    }
}
