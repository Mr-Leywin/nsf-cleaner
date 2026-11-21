using DiscCleaner.Core.Drives;
using DiscCleaner.Core.Exclusions;
using DiscCleaner.Core.Paths;
using DiscCleaner.Core.Scanning;
using DiscCleaner.Tests.TestSupport;

namespace DiscCleaner.Tests.Scanning;

public class ScanSupportTests
{
    private static ExclusionRule Folder(string path, ExclusionMode mode, params string[] allowed) =>
        new() { Id = Guid.NewGuid().ToString("N"), Kind = ExclusionKind.Folder, Value = path, Mode = mode, AllowedSubpaths = allowed };

    [Theory]
    [InlineData(@"C:\Data\Skip", true)]
    [InlineData(@"C:\Data\Skip\a\b", true)]
    [InlineData(@"C:\Data", false)]
    [InlineData(@"C:\Data\Skipped", false)]
    public void Skip_scanning_folder_rules_cover_whole_subtrees(string path, bool expected)
    {
        var evaluator = new ExclusionEvaluator([Folder(@"C:\Data\Skip", ExclusionMode.SkipScan), Folder(@"C:\Data\Locked", ExclusionMode.LockDeletion)]);

        Assert.Equal(expected, evaluator.ShouldSkipScanningSubtree(path));
        Assert.False(evaluator.ShouldSkipScanningSubtree(@"C:\Data\Locked"));
    }

    [Theory]
    [InlineData(@"C:\Browser\User Data", false)]                // carve-outs lie below
    [InlineData(@"C:\Browser\User Data\Default", false)]        // may lead to Default\Cache
    [InlineData(@"C:\Browser\User Data\Default\Cache", false)]  // the carve-out itself
    [InlineData(@"C:\Browser\User Data\Default\Cache\Data", false)]
    [InlineData(@"C:\Browser\User Data\Default\Extensions", true)]
    [InlineData(@"C:\Browser\User Data\ShaderCache", false)]
    public void Carve_outs_keep_the_way_to_them_open(string path, bool expected)
    {
        var evaluator = new ExclusionEvaluator([Folder(@"C:\Browser\User Data", ExclusionMode.SkipScan, @"*\Cache", "ShaderCache")]);

        Assert.Equal(expected, evaluator.ShouldSkipScanningSubtree(path));
    }

    [Fact]
    public void Scan_filter_uses_only_enabled_skip_scanning_rules()
    {
        var filter = new ScanFilter(
            [
                Folder(@"C:\Locked", ExclusionMode.LockDeletion),
                new ExclusionRule { Id = "e", Kind = ExclusionKind.Extension, Value = ".psd", Mode = ExclusionMode.LockDeletion },
                new ExclusionRule { Id = "g", Kind = ExclusionKind.GitRepositories, Value = "", Mode = ExclusionMode.SkipScan, IsEnabled = false },
            ],
            userProfile: null);

        Assert.False(filter.ShouldSkipDirectory(@"C:\Locked"));
        Assert.False(filter.ShouldSkipFile(@"C:\Art\a.psd"));
        Assert.False(filter.NeedsFileChecks);
        Assert.False(filter.SkipsGitRepositories);
    }

    [Theory]
    [InlineData(@"C:\", true)]
    [InlineData(@"D:\", true)]
    [InlineData(@"C:\Users\me", true)]
    [InlineData(@"C:\Users\me\repo", false)]
    public void Git_markers_at_volume_roots_and_the_profile_are_ignored(string path, bool expected)
    {
        var filter = new ScanFilter([], userProfile: @"C:\Users\me");

        Assert.Equal(expected, filter.IsIgnoredGitRoot(path));
    }

    [Theory]
    [InlineData(StorageMediaKind.Hdd, 2)]
    [InlineData(StorageMediaKind.Unknown, 3)]
    public void Spinning_and_unknown_disks_get_few_workers(StorageMediaKind media, int expected) =>
        Assert.Equal(expected, ScanParallelism.ForMedia(media));

    [Fact]
    public void SSDs_get_between_4_and_12_workers() =>
        Assert.InRange(ScanParallelism.ForMedia(StorageMediaKind.Ssd), 4, 12);

    [Fact]
    public void Folder_nodes_build_paths_find_descendants_and_sum_totals()
    {
        var root = FolderNode.CreateRoot(@"C:\", FolderFlags.None, default);
        var users = new FolderNode("Users", root, FolderFlags.None, default) { OwnSize = 10, OwnFileCount = 1 };
        var me = new FolderNode("me", users, FolderFlags.InGitRepository | FolderFlags.GitRepository, default) { OwnSize = 5, OwnFileCount = 2 };
        var src = new FolderNode("src", me, FolderFlags.InGitRepository, default) { OwnSize = 1, OwnFileCount = 1 };
        root.SetChildren([users]);
        users.SetChildren([me]);
        me.SetChildren([src]);

        root.ComputeTotals();

        Assert.Equal(@"C:\Users\me\src", src.GetFullPath());
        Assert.Same(src, root.Find(@"c:\users\ME\src"));
        Assert.Null(root.Find(@"C:\Users\other"));
        Assert.Null(users.Find(@"D:\Users"));
        Assert.Same(me, src.GetGitRepositoryRoot());
        Assert.Null(users.GetGitRepositoryRoot());
        Assert.Equal(16, root.TotalSize);
        Assert.Equal(4, root.TotalFileCount);
        Assert.Equal(3, root.TotalFolderCount);
        Assert.Equal(1, me.TotalFolderCount);
        Assert.Equal(["C:\\", "Users", "me", "src"], root.EnumerateSubtree().Select(n => n.Name));
    }

    [Fact]
    public void Cloud_placeholders_take_no_space_on_disk()
    {
        var folder = FolderNode.CreateRoot(@"C:\OneDrive", FolderFlags.None, default);
        var local = new ScannedFile(folder, @"C:\OneDrive", "a.docx", 1000, FileAttributes.Archive, default, default, default);
        var cloud = new ScannedFile(folder, @"C:\OneDrive", "b.docx", 1000, FileAttributes.ReparsePoint | (FileAttributes)0x40_0000, default, default, default);

        Assert.Equal(1000, local.SizeOnDisk);
        Assert.False(local.IsCloudPlaceholder);
        Assert.True(cloud.IsCloudPlaceholder);
        Assert.Equal(0, cloud.SizeOnDisk);
    }

    [Fact]
    public void Links_are_told_apart_from_ordinary_folders()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(temp.Combine("real"));
        Junction.Create(temp.Combine("link"), temp.Combine("real"));

        Assert.True(PathResolver.IsLink(temp.Combine("link"), isDirectory: true));
        Assert.False(PathResolver.IsLink(temp.Combine("real"), isDirectory: true));
    }
}
