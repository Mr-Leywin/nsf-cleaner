using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Config;
using NsfCleaner.Core.Models;
using NsfCleaner.Tests.TestSupport;
using NsfCleaner.UI.Services;
using NsfCleaner.UI.ViewModels;
using NsfCleaner.UI.ViewModels.Dialogs;
using NsfCleaner.UI.ViewModels.Results;

namespace NsfCleaner.Tests.UI;

/// <summary>
/// The controls that put decisions in the user's hands: keeping a duplicate with one click,
/// keeper rules for every group at once, quick selection, and the cleanup bar's options. All of
/// it in a mock system under %TEMP%, with the fake Recycle Bin.
/// </summary>
public class UserControlTests : IDisposable
{
    private readonly UiHarness _ui = new();

    public UserControlTests()
    {
        var photo = new string('p', 4096);
        PhotoPictures = FileAge.Set(_ui.Mock.CreateFile(@"Users\me\Pictures\trip\photo.jpg", photo), 30); // personal folder: locked
        PhotoDownloads = FileAge.Set(_ui.Mock.CreateFile(@"Users\me\Downloads\photo (1).jpg", photo), 20);
        PhotoBackup = FileAge.Set(_ui.Mock.CreateFile(@"Data\backup\photo.jpg", photo), 10);

        var report = new string('r', 3000);
        ReportData = FileAge.Set(_ui.Mock.CreateFile(@"Data\a\report.pdf", report), 40);
        ReportDownloads = FileAge.Set(_ui.Mock.CreateFile(@"Users\me\Downloads\report.pdf", report), 5);
        ReportDeep = FileAge.Set(_ui.Mock.CreateFile(@"Data\deep\x\y\report.pdf", report), 15);

        TempFile = FileAge.Set(_ui.Mock.CreateFile(@"Users\me\AppData\Local\Temp\old.tmp", "old temp"), 3);
    }

    private string PhotoPictures { get; }

    private string PhotoDownloads { get; }

    private string PhotoBackup { get; }

    private string ReportData { get; }

    private string ReportDownloads { get; }

    private string ReportDeep { get; }

    private string TempFile { get; }

    /// <summary>The Temp folder's row ("folder contents": old files inside it).</summary>
    private string TempFolder => _ui.Mock.At(@"Users\me\AppData\Local\Temp");

    private ResultsViewModel Results => _ui.Results;

    public void Dispose() => _ui.Dispose();

    [Fact]
    public async Task A_copy_is_kept_with_one_click_and_the_keeper_can_never_be_selected()
    {
        await _ui.ScanAsync();
        var group = GroupOf(PhotoBackup);
        Assert.Equal(PhotoPictures, group.Keeper.Path, ignoreCase: true); // created first

        Results.TryDeleteKeeperCommand.Execute(group.Keeper);
        Assert.Contains("en az bir kopya kalır", Results.StatusMessage);

        Results.KeepThisCopyCommand.Execute(Leaf(PhotoBackup));

        Assert.Equal(PhotoBackup, group.Keeper.Path, ignoreCase: true);
        Assert.DoesNotContain(Results.AllLeaves, l => Same(l.Path, PhotoBackup));
        Assert.True(Leaf(PhotoPictures).IsLocked); // the old keeper is an ordinary copy now, and Pictures is locked
        var planned = Results.BuildPlan().DuplicateGroups.Single(g => g.Id == group.Group.Id);
        Assert.Equal(PhotoBackup, planned.Files.Single(f => f.IsSuggestedKeeper).Path, ignoreCase: true);
    }

    [Fact]
    public async Task A_rule_picks_the_keeper_in_every_group_and_selects_the_other_copies()
    {
        await _ui.ScanAsync();
        Assert.True(Results.HasDuplicates);
        Assert.Contains("2 grup", Results.DuplicateSummary);

        Apply(KeeperRule.Newest);

        Assert.Equal(PhotoBackup, GroupOf(PhotoDownloads).Keeper.Path, ignoreCase: true);
        Assert.Equal(ReportDownloads, GroupOf(ReportData).Keeper.Path, ignoreCase: true);
        Assert.True(Leaf(PhotoDownloads).IsSelected);
        Assert.False(Leaf(PhotoPictures).IsSelected); // locked: never selected by a rule
        Assert.True(Leaf(ReportData).IsSelected && Leaf(ReportDeep).IsSelected);
        Assert.StartsWith("2 grupta en yeni kopya kalacak; 3 kopya", Results.StatusMessage);
        Assert.Contains("1 kopya kilitli olduğu için seçilmedi", Results.StatusMessage);
        Assert.Contains("3 kopya seçili", Results.DuplicateSummary);

        Apply(KeeperRule.Oldest); // back to the analysis' suggestion

        Assert.Equal(PhotoPictures, GroupOf(PhotoDownloads).Keeper.Path, ignoreCase: true);
        Assert.Equal(ReportData, GroupOf(ReportDeep).Keeper.Path, ignoreCase: true);
        Assert.True(Leaf(PhotoDownloads).IsSelected && Leaf(PhotoBackup).IsSelected);
        Assert.True(Leaf(ReportDownloads).IsSelected && Leaf(ReportDeep).IsSelected);

        Apply(KeeperRule.DeepestPath);
        Assert.Equal(ReportDeep, GroupOf(ReportData).Keeper.Path, ignoreCase: true);
        Apply(KeeperRule.ShortestPath);
        Assert.Equal(ReportData, GroupOf(ReportDeep).Keeper.Path, ignoreCase: true);
    }

    [Fact]
    public async Task Location_rules_keep_or_delete_what_is_in_a_folder_but_never_the_last_copy()
    {
        await _ui.ScanAsync();
        var downloads = _ui.Mock.At(@"Users\me\Downloads");
        Assert.Contains(downloads, Results.DuplicateLocationSuggestions, StringComparer.OrdinalIgnoreCase);

        Apply(KeeperRule.KeepInLocation, _ui.Mock.At("Data"));

        Assert.Equal(PhotoBackup, GroupOf(PhotoDownloads).Keeper.Path, ignoreCase: true);
        Assert.Equal(ReportData, GroupOf(ReportDeep).Keeper.Path, ignoreCase: true); // already there: it stays the keeper
        Assert.True(Leaf(PhotoDownloads).IsSelected && Leaf(ReportDownloads).IsSelected);
        Assert.False(Leaf(ReportDeep).IsSelected); // also in Data: kept as well

        Apply(KeeperRule.DeleteInLocation, downloads);

        Assert.True(Leaf(PhotoDownloads).IsSelected && Leaf(ReportDownloads).IsSelected);
        Assert.False(Leaf(ReportDeep).IsSelected || Leaf(PhotoPictures).IsSelected);
        Assert.Equal(PhotoBackup, GroupOf(PhotoDownloads).Keeper.Path, ignoreCase: true);

        Apply(KeeperRule.DeleteInLocation, _ui.Mock.RootPath); // every copy is in there
        Assert.Contains("2 grubun bütün kopyaları bu konumda; en az biri kalacağı için değişmedi", Results.StatusMessage);
        Assert.Equal(PhotoBackup, GroupOf(PhotoDownloads).Keeper.Path, ignoreCase: true);

        Apply(KeeperRule.KeepInLocation, _ui.Mock.At(@"Users\me\Videos"));
        Assert.Contains("2 grubun bu konumda kopyası yok", Results.StatusMessage);

        Results.DuplicateLocation = "not a folder";
        Assert.False(Results.ApplyDuplicateRuleCommand.CanExecute(null));
        Assert.Equal(@"D:\", ResultsViewModel.ParseLocation(" d: "));
    }

    [Fact]
    public async Task After_a_rule_the_cleanup_removes_the_selected_copies_and_keeps_every_keeper()
    {
        await _ui.ScanAsync();
        Results.ClearSelectionCommand.Execute(null);
        Apply(KeeperRule.Newest);
        _ui.Dialogs.Answer = FakeDialogService.Accept;

        await Results.CleanCommand.ExecuteAsync(null);

        Assert.True(File.Exists(PhotoBackup) && File.Exists(ReportDownloads)); // the keepers
        Assert.True(File.Exists(PhotoPictures)); // locked
        Assert.False(File.Exists(PhotoDownloads) || File.Exists(ReportData) || File.Exists(ReportDeep));
        Assert.True(File.Exists(TempFile)); // not selected
    }

    [Fact]
    public async Task Clearing_the_duplicate_selection_keeps_keepers_and_other_selections()
    {
        await _ui.ScanAsync();
        Apply(KeeperRule.Oldest);
        Assert.True(Leaf(TempFolder).IsSelected);

        Results.ClearDuplicateSelectionCommand.Execute(null);

        Assert.DoesNotContain(Results.AllLeaves, l => l.IsDuplicateCopy && l.IsSelected);
        Assert.Equal(PhotoPictures, GroupOf(PhotoDownloads).Keeper.Path, ignoreCase: true);
        Assert.True(Leaf(TempFolder).IsSelected);
        Assert.Equal("4 kopyanın seçimi kaldırıldı.", Results.StatusMessage);
    }

    [Fact]
    public async Task Levels_and_categories_are_selected_and_cleared_in_one_click()
    {
        await _ui.ScanAsync();
        var safe = Results.Rows.OfType<LevelHeaderRow>().Single(l => l.Level == RiskLevel.Safe);
        var duplicates = Results.Rows.OfType<CategoryRow>().Single(c => c.IsDuplicates);

        Results.ClearGroupCommand.Execute(safe);
        Assert.False(Leaf(TempFolder).IsSelected);
        Results.SelectGroupCommand.Execute(safe);
        Assert.True(Leaf(TempFolder).IsSelected);

        Results.SelectGroupCommand.Execute(duplicates);
        Assert.All(duplicates.Leaves.Where(l => l.IsSelectable), l => Assert.True(l.IsSelected));
        Assert.DoesNotContain(Results.BuildPlan().Items, i => Same(i.Path, PhotoPictures)); // the keeper is never in the plan

        Assert.True(Results.ClearSelectionCommand.CanExecute(null));
        Results.ClearSelectionCommand.Execute(null);
        Assert.False(Results.HasSelection);
        Assert.False(Results.ClearSelectionCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_cleanup_bar_deletes_caches_permanently_for_this_cleanup_only()
    {
        await _ui.ScanAsync();
        Results.CachesPermanently = true;

        Assert.True(Results.BuildPlan().DeleteCachesPermanently);
        Assert.False(_ui.Settings.Current.Cleanup.DeleteCachesPermanently); // the default is untouched
        Assert.Contains("Seviye 1-2 öğeler kalıcı silinir", Results.ModeHint);

        _ui.Dialogs.Answer = FakeDialogService.Accept;
        await Results.CleanCommand.ExecuteAsync(null);

        var confirm = Assert.Single(_ui.Dialogs.OfType<MessageDialogViewModel>());
        Assert.True(confirm.HasAcknowledgement); // still the strong confirmation
        Assert.False(File.Exists(TempFile));
        Assert.DoesNotContain(_ui.Bin.Calls, c => c.Contains("old.tmp", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task After_a_drive_scan_the_bar_shows_whether_the_Recycle_Bin_is_emptied()
    {
        _ui.RecycleBinInfo = new FakeRecycleBin((12_345, 3));
        _ = _ui.Main;

        await _ui.Dashboard.ScanDrivesCommand.ExecuteAsync(null);

        Assert.True(Results.HasRecycleBins);
        Assert.True(Results.EmptyRecycleBins); // Level 1, selected by default: now visible in the bar
        Assert.Equal($"Geri Dönüşüm Kutusunu boşalt ({Path.GetPathRoot(_ui.Mock.RootPath)![..2]} · 12,1 KB)", Results.EmptyRecycleBinsText);
        Assert.Contains("Geri Dönüşüm Kutusu boşaltılır", Results.ModeHint);

        Results.EmptyRecycleBins = false;

        Assert.DoesNotContain(Results.AllLeaves, l => l.Candidate.Kind == CandidateKind.RecycleBin && l.IsSelected);
        Assert.DoesNotContain("boşaltılır", Results.ModeHint);
        Assert.DoesNotContain(Results.BuildPlan().Items, i => i.Kind == CandidateKind.RecycleBin);
    }

    [Fact]
    public async Task The_dashboard_can_leave_the_duplicate_search_out_and_remembers_it()
    {
        _ = _ui.Main;
        Assert.True(_ui.Dashboard.FindDuplicates && _ui.Dashboard.FindOrphanedAppData); // on by default

        _ui.Dashboard.FindDuplicates = false;
        Assert.False(_ui.Get<SettingsStore>().Load().Settings.Scan.FindDuplicates); // saved at once

        await _ui.ScanAsync();
        Assert.False(Results.HasDuplicates);
        Assert.DoesNotContain(Results.AllLeaves, l => l.IsDuplicateCopy);

        _ui.Dashboard.FindDuplicates = true;
        await _ui.ScanAsync();
        Assert.True(Results.HasDuplicates);
    }

    private void Apply(KeeperRule rule, string? location = null)
    {
        Results.SelectDuplicateRuleCommand.Execute(KeeperRuleOption.All.Single(o => o.Rule == rule));
        if (location is not null)
        {
            Results.DuplicateLocation = location;
        }

        Assert.True(Results.ApplyDuplicateRuleCommand.CanExecute(null));
        Results.ApplyDuplicateRuleCommand.Execute(null);
    }

    private CandidateRow Leaf(string path) => Results.AllLeaves.Single(l => Same(l.Path, path));

    private DuplicateGroupRow GroupOf(string path) =>
        Results.AllLeaves.Where(l => l.DuplicateGroup is not null).Select(l => l.DuplicateGroup!)
            .First(g => Same(g.Keeper.Path, path) || g.Copies.Any(c => Same(c.Path, path)));

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
