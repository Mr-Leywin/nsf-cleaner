using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Config;
using NsfCleaner.Core.Deletion;
using NsfCleaner.Core.Exclusions;
using NsfCleaner.Core.Models;
using NsfCleaner.Tests.TestSupport;
using NsfCleaner.UI.Services;
using NsfCleaner.UI.ViewModels;
using NsfCleaner.UI.ViewModels.Dialogs;
using NsfCleaner.UI.ViewModels.Results;

namespace NsfCleaner.Tests.UI;

/// <summary>
/// End to end through the view-models, as a user would click: dashboard → scan → results →
/// simulation / cleanup. Everything happens in a mock system under %TEMP%; the Recycle Bin is
/// a fake, dialogs are answered by <see cref="FakeDialogService"/>.
/// </summary>
public class CleanupFlowTests : IDisposable
{
    private const string Megabytes2 = "2mb";

    private readonly UiHarness _ui = new();

    public CleanupFlowTests()
    {
        TempFile = FileAge.Set(_ui.Mock.CreateFile(@"Users\me\AppData\Local\Temp\old.tmp", "old temp"), 3);
        ChromeCache = _ui.Mock.CreateFile(@"Users\me\AppData\Local\Google\Chrome\User Data\Default\Cache\Cache_Data\f_1", "cache");
        ChromeLogin = _ui.Mock.CreateFile(@"Users\me\AppData\Local\Google\Chrome\User Data\Default\Login Data", "secret");
        BigDownload = _ui.Mock.CreateFile(@"Users\me\Downloads\movie.mkv", Content(Megabytes2));
        BigDocument = _ui.Mock.CreateFile(@"Users\me\Documents\holiday.mp4", Content(Megabytes2 + "doc"));
        Thesis = _ui.Mock.CreateFile(@"Users\me\Documents\thesis.docx", "thesis");
    }

    private string TempFile { get; }

    private string ChromeCache { get; }

    private string ChromeLogin { get; }

    private string BigDownload { get; }

    private string BigDocument { get; }

    private string Thesis { get; }

    private ResultsViewModel Results => _ui.Results;

    private FakeDialogService Dialogs => _ui.Dialogs;

    public void Dispose() => _ui.Dispose();

    [Fact]
    public async Task Dashboard_shows_the_drives_and_a_folder_scan_opens_the_results()
    {
        _ = _ui.Main;
        var drive = Assert.Single(_ui.Dashboard.Drives);
        Assert.True(drive.IsSelected);
        Assert.Equal("NVMe SSD · Mock NVMe", drive.MediaLine);
        Assert.Contains("diskini tara", _ui.Dashboard.ScanButtonText);

        await _ui.ScanAsync();

        Assert.Same(Results, _ui.Navigation.CurrentPage);
        Assert.True(Results.HasResults);
        Assert.True(_ui.Dashboard.HasResults);
        Assert.DoesNotContain(Results.AllLeaves, l => l.Candidate.Kind == CandidateKind.RecycleBin); // folder scan
        Assert.True(Leaf(BigDocument).IsLocked);
        Assert.False(Leaf(BigDownload).IsSelected); // Level 3 never preselected
        Assert.True(Results.AllLeaves.Where(l => l.Level <= RiskLevel.Regenerable && l.IsSelectable && l.Candidate.SuggestByDefault).All(l => l.IsSelected));
    }

    [Fact]
    public async Task Cleaning_moves_the_selection_to_the_Recycle_Bin_after_one_confirmation()
    {
        await _ui.ScanAsync();
        Dialogs.Answer = FakeDialogService.Accept;

        await Results.CleanCommand.ExecuteAsync(null);

        Assert.False(File.Exists(TempFile));
        Assert.False(File.Exists(ChromeCache));
        Assert.True(File.Exists(ChromeLogin));
        Assert.True(File.Exists(BigDownload));
        Assert.True(File.Exists(Thesis));
        Assert.NotEmpty(Directory.GetFileSystemEntries(_ui.Bin.BinPath));

        var confirm = Assert.Single(Dialogs.OfType<MessageDialogViewModel>());
        Assert.Equal("Temizliği başlat", confirm.Title);
        Assert.False(confirm.HasAcknowledgement);
        Assert.Single(Dialogs.OfType<ProgressDialogViewModel>());
        var report = Assert.Single(Dialogs.OfType<CleanupReportDialogViewModel>());
        Assert.False(report.IsPreview);
        Assert.NotNull(report.AuditLogPath);

        Assert.DoesNotContain(Results.AllLeaves, l => l.Path.Contains(@"\Temp", StringComparison.OrdinalIgnoreCase) && l.Level == RiskLevel.Safe);
        Assert.False(Results.HasSelection);
    }

    [Fact]
    public async Task Simulation_deletes_nothing_and_can_go_on_to_the_real_cleanup()
    {
        await _ui.ScanAsync();
        Dialogs.Answer = d => d is CleanupReportDialogViewModel ? DialogChoice.Secondary : DialogChoice.Primary;

        await Results.PreviewCommand.ExecuteAsync(null);

        var preview = Assert.Single(Dialogs.OfType<CleanupReportDialogViewModel>());
        Assert.True(preview.IsPreview);
        Assert.All(preview.Rows, r => Assert.Equal(CleanupOutcome.WouldClean, r.Outcome));
        Assert.True(File.Exists(TempFile));
        Assert.True(File.Exists(ChromeCache));
        Assert.Empty(_ui.Bin.Calls);
        Assert.Empty(Dialogs.OfType<MessageDialogViewModel>()); // closing the preview asks nothing

        Dialogs.Shown.Clear();
        Dialogs.Answer = FakeDialogService.Accept;
        await Results.PreviewCommand.ExecuteAsync(null);

        Assert.Equal(2, Dialogs.OfType<CleanupReportDialogViewModel>().Count()); // preview, then the result
        Assert.False(File.Exists(TempFile));
        Assert.False(File.Exists(ChromeCache));
    }

    [Fact]
    public async Task Permanent_deletion_needs_the_ticked_acknowledgement()
    {
        await _ui.ScanAsync();
        Results.IsPermanentMode = true;
        MessageDialogViewModel? danger = null;
        Dialogs.Answer = d =>
        {
            danger = d as MessageDialogViewModel;
            return DialogChoice.Primary; // pressing the button without ticking the box does nothing
        };

        await Results.CleanCommand.ExecuteAsync(null);

        Assert.NotNull(danger);
        Assert.Equal(DialogTone.Danger, danger.Tone);
        Assert.Equal("Kalıcı olarak sil", danger.PrimaryText);
        Assert.True(danger.HasAcknowledgement);
        Assert.True(File.Exists(TempFile));
        Assert.Empty(Dialogs.OfType<ProgressDialogViewModel>());

        Dialogs.Answer = FakeDialogService.Accept;
        await Results.CleanCommand.ExecuteAsync(null);

        Assert.False(File.Exists(TempFile));
        Assert.False(File.Exists(ChromeCache));
        Assert.DoesNotContain(_ui.Bin.Calls, c => c.StartsWith("recycle:", StringComparison.Ordinal)); // nothing went to the bin
    }

    [Fact]
    public void Acknowledgement_gates_the_main_button()
    {
        var dialog = new MessageDialogViewModel
        {
            Title = "Kalıcı silme",
            Tone = DialogTone.Danger,
            Message = "x",
            PrimaryText = "Kalıcı olarak sil",
            AcknowledgementText = "Anlıyorum",
        };

        Assert.False(dialog.PrimaryCommand.CanExecute(null));
        dialog.IsAcknowledged = true;
        Assert.True(dialog.PrimaryCommand.CanExecute(null));
        Assert.True(dialog.IsDestructive);
    }

    [Fact]
    public async Task Open_browsers_are_named_before_their_cache_is_cleaned()
    {
        await _ui.ScanAsync();
        _ui.RunningProcesses.Add("chrome");
        Dialogs.Answer = d => d is MessageDialogViewModel { Title: "Açık programlar var" } ? DialogChoice.Tertiary : DialogChoice.Primary;

        await Results.CleanCommand.ExecuteAsync(null);

        var warning = Assert.Single(Dialogs.OfType<MessageDialogViewModel>());
        Assert.Contains("Google Chrome", warning.Message);
        Assert.True(File.Exists(ChromeCache)); // "Vazgeç"
        Assert.True(File.Exists(TempFile));

        _ = _ui.Dashboard; // the dashboard shows the same warning
        _ui.Dashboard.RefreshCommand.Execute(null);
        Assert.Equal("Açık: Google Chrome", _ui.Dashboard.RunningAppsText);

        Dialogs.Shown.Clear();
        Dialogs.Answer = FakeDialogService.Accept; // "Yine de devam et"
        await Results.CleanCommand.ExecuteAsync(null);
        Assert.False(File.Exists(ChromeCache));
    }

    [Fact]
    public async Task A_lock_lifted_from_the_context_menu_lets_only_that_file_go()
    {
        await _ui.ScanAsync();
        var row = Leaf(BigDocument);
        Assert.True(row.CanLift);
        Dialogs.Answer = FakeDialogService.Accept;
        ClearSelection();

        await Results.LiftLockCommand.ExecuteAsync(row);

        Assert.True(row.IsSelectable);
        Assert.True(row.IsSelected);
        Assert.True(row.IsLiftedByUser);
        var lifted = Assert.Single(Results.BuildPlan().UnlockedItems);
        Assert.Equal((BigDocument, BuiltInExclusions.PersonalDocumentsId), (lifted.Path, lifted.RuleId));

        await Results.CleanCommand.ExecuteAsync(null);

        Assert.False(File.Exists(BigDocument));
        Assert.True(File.Exists(Thesis)); // the rest of Documents stays protected
        Assert.Empty(Settings().Exclusions.BuiltInOverrides); // nothing was saved
    }

    [Fact]
    public async Task Putting_the_lock_back_makes_the_file_unselectable_again()
    {
        await _ui.ScanAsync();
        var row = Leaf(BigDocument);
        Dialogs.Answer = FakeDialogService.Accept;
        await Results.LiftLockCommand.ExecuteAsync(row);

        Results.RestoreLockCommand.Execute(row);

        Assert.True(row.IsLocked);
        Assert.False(row.IsSelected);
        Assert.Empty(Results.BuildPlan().UnlockedItems);
    }

    [Fact]
    public async Task Declining_the_unlock_dialog_changes_nothing()
    {
        await _ui.ScanAsync();
        var row = Leaf(BigDocument);

        await Results.LiftLockCommand.ExecuteAsync(row); // default answer: "Vazgeç"

        Assert.True(row.IsLocked);
        Assert.Empty(Results.LiftedLocks);
    }

    [Fact]
    public async Task Adding_an_exclusion_locks_the_item_and_is_saved()
    {
        await _ui.ScanAsync();
        var row = Leaf(BigDownload);
        row.IsSelected = true;

        Results.ExcludeItemCommand.Execute(row);

        Assert.True(row.IsLocked);
        Assert.False(row.IsSelected);
        Assert.Contains("kilitli", Results.StatusMessage);
        var rule = Assert.Single(Settings().Exclusions.UserRules);
        Assert.Equal((ExclusionKind.File, ExclusionMode.LockDeletion), (rule.Kind, rule.Mode));
        Assert.Equal(BigDownload, rule.Value, ignoreCase: true);

        Results.ExcludeItemCommand.Execute(row);
        Assert.Single(Settings().Exclusions.UserRules); // no duplicates
    }

    [Fact]
    public async Task Skipping_a_folder_keeps_it_out_of_the_next_scan()
    {
        await _ui.ScanAsync();

        Results.SkipFolderCommand.Execute(Leaf(BigDownload));
        Assert.Equal(ExclusionMode.SkipScan, Assert.Single(Settings().Exclusions.UserRules).Mode);
        Assert.Contains("Taramada atlanıyor", Leaf(BigDownload).LockText);

        await Results.RescanCommand.ExecuteAsync(null);

        Assert.DoesNotContain(Results.AllLeaves, l => l.Path.Equals(BigDownload, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Emptying_the_Recycle_Bin_from_the_dashboard_asks_for_the_strong_confirmation()
    {
        _ui.Bin.Put(TempFile);
        _ui.Bin.Put(BigDownload);
        _ui.RecycleBinInfo = new FakeRecycleBin((12_345, 2));
        _ = _ui.Main;
        Assert.True(_ui.Dashboard.HasRecycleBinItems);

        await _ui.Dashboard.EmptyRecycleBinCommand.ExecuteAsync(null); // "Vazgeç"

        var danger = Assert.Single(Dialogs.OfType<MessageDialogViewModel>());
        Assert.Equal(DialogTone.Danger, danger.Tone);
        Assert.Contains(danger.Bullets, b => b.Contains("Geri Dönüşüm Kutusu boşaltılır", StringComparison.Ordinal));
        Assert.Equal(2, _ui.Bin.ItemCount);

        Dialogs.Answer = FakeDialogService.Accept;
        await _ui.Dashboard.EmptyRecycleBinCommand.ExecuteAsync(null);

        // The fake bin's folder was emptied item by item; the real Recycle Bin is never touched.
        Assert.Equal(0, _ui.Bin.ItemCount);
        Assert.Empty(_ui.Bin.Calls);
        var progress = Assert.Single(Dialogs.OfType<ProgressDialogViewModel>());
        Assert.Equal("Temizleniyor", progress.Title);
        var report = Assert.Single(Dialogs.OfType<CleanupReportDialogViewModel>());
        Assert.Equal("Temizlik tamamlandı", report.Title);
    }

    [Fact]
    public async Task Skipped_items_stay_listed_with_the_reason()
    {
        await _ui.ScanAsync();
        ClearSelection();
        var row = Leaf(BigDownload);
        row.IsSelected = true;
        File.SetLastWriteTimeUtc(BigDownload, DateTime.UtcNow.AddMinutes(5)); // changed after the analysis
        Dialogs.Answer = FakeDialogService.Accept;

        await Results.CleanCommand.ExecuteAsync(null);

        Assert.True(File.Exists(BigDownload));
        Assert.Contains(Results.AllLeaves, l => ReferenceEquals(l, row));
        Assert.False(row.IsSelected);
        Assert.StartsWith("Atlandı:", row.StatusNote);
    }

    [Fact]
    public async Task Shell_actions_use_the_selected_path()
    {
        await _ui.ScanAsync();
        var row = Leaf(BigDownload);

        Results.ShowInExplorerCommand.Execute(row);
        Results.CopyPathCommand.Execute(row);

        Assert.Equal([BigDownload], _ui.Shell.Shown);
        Assert.Equal(BigDownload, _ui.Shell.Clipboard);
    }

    // ------------------------------------------------------------------ helpers

    private static string Content(string seed) => seed + new string('x', 2 * 1024 * 1024);

    private CandidateRow Leaf(string path) =>
        Results.AllLeaves.Single(l => l.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

    private void ClearSelection()
    {
        foreach (var leaf in Results.AllLeaves.Where(l => l.IsSelected).ToList())
        {
            leaf.IsSelected = false;
        }
    }

    private AppSettings Settings() => _ui.Get<SettingsStore>().Load().Settings;
}
