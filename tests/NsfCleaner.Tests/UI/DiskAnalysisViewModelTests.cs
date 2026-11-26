using NsfCleaner.Core.Config;
using NsfCleaner.Core.Exclusions;
using NsfCleaner.Tests.TestSupport;
using NsfCleaner.UI.ViewModels;
using NsfCleaner.UI.ViewModels.DiskAnalysis;

namespace NsfCleaner.Tests.UI;

/// <summary>The folder size tree, on a scanned mock system under %TEMP% (read-only).</summary>
public class DiskAnalysisViewModelTests : IDisposable
{
    private readonly UiHarness _ui = new();

    public DiskAnalysisViewModelTests()
    {
        _ui.Mock.CreateFile(@"Data\big\a.bin", new string('a', 300_000));
        _ui.Mock.CreateFile(@"Data\big\deep\b.bin", new string('b', 100_000));
        _ui.Mock.CreateFile(@"Data\small\c.bin", new string('c', 50_000));
        _ui.Mock.CreateFile(@"Data\notes.txt", new string('n', 120_000));
    }

    private DiskAnalysisViewModel Page => _ui.Get<DiskAnalysisViewModel>();

    public void Dispose() => _ui.Dispose();

    [Fact]
    public async Task Without_a_scan_the_page_offers_a_scan_and_stays_open_afterwards()
    {
        _ = _ui.Main;
        _ui.Navigation.NavigateTo(Page);

        Assert.True(Page.ShowEmptyState);
        Assert.Equal([_ui.Mock.RootPath], Page.Drives.Select(d => d.Root));

        await Page.ScanFolderCommand.ExecuteAsync(null);

        Assert.True(Page.HasTree);
        Assert.False(Page.ShowEmptyState);
        Assert.Same(Page, _ui.Navigation.CurrentPage); // unlike the dashboard, it does not jump to the results
        Assert.True(_ui.Results.HasResults);           // but the results are ready too
    }

    [Fact]
    public async Task A_scan_from_elsewhere_shows_up_here_as_the_tree()
    {
        await _ui.ScanAsync();

        var root = Assert.Single(Page.Rows, r => r.IsRoot);
        Assert.True(root.IsExpanded);
        Assert.Contains("dosya", Page.Summary);
    }

    [Fact]
    public async Task Folders_are_listed_largest_first_with_their_share_and_own_files()
    {
        await _ui.ScanAsync();
        var data = Row("Data");

        data.IsExpanded = true;

        var children = Children(data);
        Assert.Equal(["big", "Bu klasördeki dosyalar", "small"], children.Select(c => c.Name));
        var big = children[0];
        Assert.Equal(400_000, big.Size);
        Assert.Equal(data.Size, big.ParentSize);
        Assert.InRange(big.Percent, 70, 72); // 400 000 of 570 000
        Assert.Equal("2 dosya · 1 klasör", big.CountText);
        var files = children[1];
        Assert.Equal(FolderRowKind.Files, files.Kind);
        Assert.Equal("1 dosya", files.CountText);
        Assert.False(files.CanExpand);
    }

    [Fact]
    public async Task Collapsing_removes_the_whole_subtree_and_Left_goes_to_the_parent()
    {
        await _ui.ScanAsync();
        var data = Row("Data");
        data.IsExpanded = true;
        var big = Children(data)[0];
        big.IsExpanded = true;
        var before = Page.Rows.Count;

        Page.SelectedRow = Children(big)[0];
        Page.CollapseCommand.Execute(null);
        Assert.Same(big, Page.SelectedRow);

        data.IsExpanded = false;
        Assert.True(Page.Rows.Count < before);
        Assert.DoesNotContain(big, Page.Rows);
    }

    [Fact]
    public async Task Very_wide_folders_are_capped_with_a_summary_line()
    {
        for (var i = 0; i < DiskAnalysisViewModel.MaxChildren + 4; i++)
        {
            _ui.Mock.CreateFile($@"Wide\f{i:000}\x.bin", "x");
        }

        await _ui.ScanAsync();
        var wide = Row("Wide");
        wide.IsExpanded = true;

        var children = Children(wide);
        Assert.Equal(DiskAnalysisViewModel.MaxChildren + 1, children.Count);
        var more = children[^1];
        Assert.Equal(FolderRowKind.More, more.Kind);
        Assert.Equal("… ve 4 küçük klasör daha", more.Name);
    }

    [Fact]
    public async Task The_context_menu_adds_skip_and_lock_exclusions()
    {
        await _ui.ScanAsync();
        var data = Row("Data");
        data.IsExpanded = true;
        var big = Children(data).Single(c => c.Name == "big");
        var small = Children(data).Single(c => c.Name == "small");

        Page.SkipFolderCommand.Execute(big);
        Page.LockFolderCommand.Execute(small);

        var rules = _ui.Get<SettingsStore>().Load().Settings.Exclusions.UserRules;
        Assert.Equal(
            [(ExclusionMode.SkipScan, big.Path), (ExclusionMode.LockDeletion, small.Path)],
            rules.Select(r => (r.Mode, r.Value)));
        Assert.StartsWith("Atlanıyor", big.ExclusionText);
        Assert.StartsWith("Kilitli", small.ExclusionText);
        Assert.Contains("kilitli", Page.StatusMessage);
    }

    [Fact]
    public async Task Open_and_copy_use_the_folder_path()
    {
        await _ui.ScanAsync();
        var data = Row("Data");

        Page.ShowInExplorerCommand.Execute(data);
        Page.CopyPathCommand.Execute(data);

        Assert.Equal([_ui.At("Data")], _ui.Shell.Shown);
        Assert.Equal(_ui.At("Data"), _ui.Shell.Clipboard);
    }

    private FolderRow Row(string name) => Page.Rows.Single(r => r.Name == name);

    private List<FolderRow> Children(FolderRow parent)
    {
        var index = Page.Rows.IndexOf(parent);
        return [.. Page.Rows.Skip(index + 1).TakeWhile(r => r.Depth > parent.Depth).Where(r => r.Depth == parent.Depth + 1)];
    }
}
