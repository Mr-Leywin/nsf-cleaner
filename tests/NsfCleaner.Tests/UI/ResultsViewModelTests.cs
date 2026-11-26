using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Exclusions;
using NsfCleaner.Core.Models;
using NsfCleaner.Core.Protection;
using NsfCleaner.Core.Scanning;
using NsfCleaner.Tests.TestSupport;
using NsfCleaner.UI.Services;
using NsfCleaner.UI.ViewModels;
using NsfCleaner.UI.ViewModels.Results;

namespace NsfCleaner.Tests.UI;

/// <summary>The results list built from hand-made reports: grouping, defaults, selection, filters, duplicates.</summary>
public class ResultsViewModelTests : IDisposable
{
    private readonly UiHarness _ui = new();

    public void Dispose() => _ui.Dispose();

    private ResultsViewModel Results => _ui.Results;

    [Fact]
    public void Items_are_grouped_by_level_and_only_safe_suggestions_start_selected()
    {
        Load(
            Item("temp", CleanupCategory.TempFiles, RiskLevel.Safe, 100),
            Item("empty", CleanupCategory.EmptyFolders, RiskLevel.Safe, 0) with { Kind = CandidateKind.Folder, SuggestByDefault = false },
            Item("chrome", CleanupCategory.BrowserCache, RiskLevel.Regenerable, 200),
            Item("video.mp4", CleanupCategory.LargeFiles, RiskLevel.Review, 1000),
            Item("pagefile.sys", CleanupCategory.LargeFiles, RiskLevel.Protected, 5000) with { Protection = ProtectionReason.VolumeSystemArea });

        Assert.Equal(
            [RiskLevel.Safe, RiskLevel.Regenerable, RiskLevel.Review, RiskLevel.Protected],
            Results.Rows.OfType<LevelHeaderRow>().Select(l => l.Level));
        Assert.Equal(["temp", "chrome"], Selected());
        Assert.Equal(300, Results.SelectedBytes);
        Assert.True(Results.HasSelection);

        var protectedRow = Leaf("pagefile.sys");
        protectedRow.IsSelected = true;
        Assert.False(protectedRow.IsSelected);
        Assert.False(protectedRow.IsSelectable);
        Assert.Contains("Seviye 4", protectedRow.StateTooltip);
    }

    [Fact]
    public void Locked_items_cannot_be_selected_and_say_how_to_unlock()
    {
        Load(Item("thesis.docx", CleanupCategory.LargeFiles, RiskLevel.Review, 10) with { Lock = DocumentsLock() });

        var row = Leaf("thesis.docx");
        row.IsSelected = true;

        Assert.False(row.IsSelected);
        Assert.True(row.CanLift);
        Assert.Equal("Kilitli · Belgeler", row.LockText);
        Assert.Contains("Kilidi kaldır", row.StateTooltip);
    }

    [Fact]
    public void A_category_checkbox_selects_only_the_selectable_items_the_filter_shows()
    {
        Load(
            Item("a-movie.mkv", CleanupCategory.LargeFiles, RiskLevel.Review, 10),
            Item("b-movie.mkv", CleanupCategory.LargeFiles, RiskLevel.Review, 20),
            Item("backup.zip", CleanupCategory.LargeFiles, RiskLevel.Review, 30),
            Item("locked.mkv", CleanupCategory.LargeFiles, RiskLevel.Review, 40) with { Lock = DocumentsLock() });
        var category = Category(CleanupCategory.LargeFiles);

        Results.SearchText = "movie";
        category.IsChecked = true;

        Assert.Equal(["a-movie.mkv", "b-movie.mkv"], Selected().Order());
        Assert.True(category.IsChecked);

        Results.SearchText = string.Empty;
        Assert.Null(category.IsChecked); // backup.zip is not selected
        category.IsChecked = false;
        Assert.Empty(Selected());
    }

    [Fact]
    public void Level_filters_search_and_selected_only_narrow_the_rows()
    {
        Load(
            Item("temp", CleanupCategory.TempFiles, RiskLevel.Safe, 100),
            Item("big.iso", CleanupCategory.LargeFiles, RiskLevel.Review, 1000));
        ExpandAll();

        Results.LevelFilters.Single(f => f.Info.Level == RiskLevel.Review).IsActive = false;
        Assert.DoesNotContain(Results.Rows.OfType<CandidateRow>(), r => r.Name == "big.iso");

        Results.LevelFilters.Single(f => f.Info.Level == RiskLevel.Review).IsActive = true;
        Results.SearchText = "ISO";
        Assert.Equal(["big.iso"], Results.Rows.OfType<CandidateRow>().Select(r => r.Name));

        Results.SearchText = string.Empty;
        Results.ShowSelectedOnly = true;
        Assert.Equal(["temp"], Results.Rows.OfType<CandidateRow>().Select(r => r.Name));

        Results.LevelFilters.Single(f => f.Info.Level == RiskLevel.Safe).IsActive = false;
        Assert.False(Results.HasVisibleRows);
    }

    [Fact]
    public void Expanding_and_collapsing_a_category_inserts_and_removes_its_items()
    {
        Load(
            Item("one", CleanupCategory.LargeFiles, RiskLevel.Review, 1),
            Item("two", CleanupCategory.LargeFiles, RiskLevel.Review, 2));
        var category = Category(CleanupCategory.LargeFiles);
        var before = Results.Rows.Count;

        category.IsExpanded = true;
        Assert.Equal(before + 2, Results.Rows.Count);
        Assert.Equal(Results.Rows.IndexOf(category) + 1, Results.Rows.IndexOf(Leaf("two"))); // largest first

        category.IsExpanded = false;
        Assert.Equal(before, Results.Rows.Count);
    }

    [Fact]
    public void Duplicate_groups_show_the_kept_copy_and_never_offer_it()
    {
        var group = Group("g1", Path("keep.jpg"), Path("copy1.jpg"), Path("copy2.jpg"));
        Load([Duplicate("copy1.jpg", group), Duplicate("copy2.jpg", group)], [group]);
        Category(CleanupCategory.Duplicates).IsExpanded = true;
        var row = Results.Rows.OfType<DuplicateGroupRow>().Single();

        Assert.Equal(Path("keep.jpg"), row.Keeper.Path);
        Assert.Equal(2, row.Copies.Count);
        Assert.Contains(row.Keeper, Results.Rows); // groups open expanded, so the kept copy is always in sight
        Assert.True(Results.Rows.IndexOf(row.Keeper) < Results.Rows.IndexOf(row.Copies[0]));

        row.IsChecked = true;
        var plan = Results.BuildPlan();
        Assert.Equal([Path("copy1.jpg"), Path("copy2.jpg")], plan.Items.Select(i => i.Path).Order());
        Assert.DoesNotContain(plan.Items, i => i.Path == Path("keep.jpg"));
        Assert.True(plan.DuplicateGroups.Single().Files.Single(f => f.IsSuggestedKeeper).Path == Path("keep.jpg"));
    }

    [Fact]
    public void Keeping_another_copy_swaps_the_keeper_and_leaves_the_old_one_unselected()
    {
        var group = Group("g1", Path("keep.jpg"), Path("copy1.jpg"));
        Load([Duplicate("copy1.jpg", group)], [group]);
        var row = Category(CleanupCategory.Duplicates).Children.OfType<DuplicateGroupRow>().Single();
        row.Copies[0].IsSelected = true;

        Results.KeepThisCopyCommand.Execute(row.Copies[0]);

        Assert.Equal(Path("copy1.jpg"), row.Keeper.Path);
        var old = Assert.Single(row.Copies);
        Assert.Equal(Path("keep.jpg"), old.Path);
        Assert.False(old.IsSelected);
        Assert.Empty(Results.BuildPlan().Items);
        Assert.Equal(Path("copy1.jpg"), Results.BuildPlan().DuplicateGroups.Single().Files.Single(f => f.IsSuggestedKeeper).Path);
    }

    [Fact]
    public void Space_toggles_the_current_row_and_Enter_expands_it()
    {
        Load(Item("one", CleanupCategory.LargeFiles, RiskLevel.Review, 1));
        var category = Category(CleanupCategory.LargeFiles);

        Results.SelectedRow = category;
        Results.ToggleExpandCommand.Execute(null);
        Assert.True(category.IsExpanded);

        Results.SelectedRow = Leaf("one");
        Results.ToggleCurrentCommand.Execute(null);
        Assert.True(Leaf("one").IsSelected);
    }

    [Fact]
    public void The_bar_and_details_follow_the_delete_mode()
    {
        Load(Item("temp", CleanupCategory.TempFiles, RiskLevel.Safe, 100) with { Kind = CandidateKind.FolderContents, Filter = new ContentFilter { MinAge = TimeSpan.FromDays(1) } });
        Results.SelectedRow = Leaf("temp");

        Assert.Equal("Temizle", Results.CleanButtonText);
        Assert.Contains("Geri Dönüşüm Kutusuna", Results.SelectedDeletionText);
        Assert.Contains("1 günden eski", Results.SelectedDeletionText);

        Results.IsPermanentMode = true;
        Assert.Equal("Kalıcı olarak sil", Results.CleanButtonText);
        Assert.Contains("kalıcı olarak silinir", Results.SelectedDeletionText);
        Assert.Contains("geri alınamaz", Results.ModeHint);
    }

    // ------------------------------------------------------------------ helpers

    private string Path(string name) => _ui.At(@"Data\" + name);

    private CleanupCandidate Item(string name, CleanupCategory category, RiskLevel level, long size) => new()
    {
        Path = Path(name),
        Kind = CandidateKind.File,
        Category = category,
        Level = level,
        RuleId = category.ToString(),
        Title = category.ToString(),
        Size = size,
        FileCount = 1,
        LastWriteTimeUtc = DateTime.UtcNow.AddDays(-40),
    };

    private CleanupCandidate Duplicate(string name, DuplicateGroup group) =>
        Item(name, CleanupCategory.Duplicates, RiskLevel.Review, group.Size) with { DuplicateGroupId = group.Id, RuleId = "duplicates" };

    private static DuplicateGroup Group(string id, params string[] paths) => new()
    {
        Id = id,
        Hash = new string('a', 64),
        Size = 2048,
        Files = [.. paths.Select((p, i) => new DuplicateFile(p, DateTime.UtcNow.AddDays(-100 + i), DateTime.UtcNow.AddDays(-100 + i), IsSuggestedKeeper: i == 0))],
    };

    private static ExclusionMatch DocumentsLock() => new(
        new ExclusionRule { Id = BuiltInExclusions.PersonalDocumentsId, Kind = ExclusionKind.Folder, Value = "x", Label = "Belgeler", IsBuiltIn = true },
        ExclusionMatchType.Inside);

    private void Load(params CleanupCandidate[] candidates) => Load(candidates, []);

    private void Load(IReadOnlyList<CleanupCandidate> candidates, IReadOnlyList<DuplicateGroup> groups) =>
        Results.Load(new ScanOutcome(
            [_ui.Mock.RootPath],
            WholeDrives: false,
            new ScanResult { Roots = [], Errors = [] },
            new CleanupReport { Candidates = candidates, DuplicateGroups = groups },
            DateTime.UtcNow));

    private void ExpandAll() => Results.ExpandAllCommand.Execute(null);

    private CandidateRow Leaf(string name) => Results.AllLeaves.Single(l => l.Name == name);

    private CategoryRow Category(CleanupCategory category) =>
        Results.Rows.OfType<CategoryRow>().Single(c => c.Category == category);

    private List<string> Selected() => [.. Results.AllLeaves.Where(l => l.IsSelected).Select(l => l.Name)];
}
