using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Models;
using NsfCleaner.UI.Helpers;
using NsfCleaner.UI.Services;

namespace NsfCleaner.UI.ViewModels;

/// <summary>A level total of the last scan on the dashboard.</summary>
public sealed record LevelSummary(RiskLevelInfo Info, string SizeText, string CountText)
{
    /// <summary>Read by screen readers for this list item.</summary>
    public override string ToString() => $"{Info.Title}: {SizeText}";
}

/// <summary>
/// The start screen: disks with their fill level, the Recycle Bin, open programs that hold
/// caches, the scan (with pause / cancel) and a summary of the last results.
/// </summary>
public sealed partial class DashboardViewModel : PageViewModel
{
    private static readonly TimeSpan AppsRefreshInterval = TimeSpan.FromSeconds(5);

    private readonly IDriveSource _drives;
    private readonly IRecycleBinInfo _recycleBin;
    private readonly IRunningAppsDetector _apps;
    private readonly ResultsViewModel _results;
    private readonly CleanupRunner _runner;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly INavigationService _navigation;
    private readonly SettingsService _settings;
    private CancellationTokenSource? _appsWatch;

    public DashboardViewModel(
        IDriveSource drives,
        IRecycleBinInfo recycleBin,
        IRunningAppsDetector apps,
        ScanWorkflow workflow,
        ResultsViewModel results,
        CleanupRunner runner,
        IDialogService dialogs,
        IShellService shell,
        INavigationService navigation,
        SettingsService settings)
    {
        _drives = drives;
        _recycleBin = recycleBin;
        _apps = apps;
        Workflow = workflow;
        _results = results;
        _runner = runner;
        _dialogs = dialogs;
        _shell = shell;
        _navigation = navigation;
        _settings = settings;

        Workflow.PropertyChanged += OnWorkflowChanged;
        _runner.PropertyChanged += (_, _) => NotifyCommands();
        _results.PropertyChanged += OnResultsChanged;
        _settings.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(FindDuplicates));
            OnPropertyChanged(nameof(FindOrphanedAppData));
        };
    }

    /// <summary>The scan also looks for duplicate files (saved; the longest part of the analysis).</summary>
    public bool FindDuplicates
    {
        get => _settings.Current.Scan.FindDuplicates;
        set => SaveScope(s => s with { FindDuplicates = value }, nameof(FindDuplicates));
    }

    /// <summary>The scan also looks for data left behind by uninstalled programs (saved).</summary>
    public bool FindOrphanedAppData
    {
        get => _settings.Current.Scan.FindOrphanedAppData;
        set => SaveScope(s => s with { FindOrphanedAppData = value }, nameof(FindOrphanedAppData));
    }

    [ObservableProperty]
    public partial string? ScopeMessage { get; private set; }

    private void SaveScope(Func<Core.Config.ScanSettings, Core.Config.ScanSettings> change, string property)
    {
        try
        {
            _settings.Update(s => s with { Scan = change(s.Scan) });
            ScopeMessage = null;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            ScopeMessage = $"Seçim kaydedilemedi: {ex.Message}";
        }

        OnPropertyChanged(property);
    }

    public override string Title => "Ana Ekran";

    public override string Description => "Disklerin, Geri Dönüşüm Kutusu ve tek tıkla tarama.";

    public override string IconGlyph => "";

    public ScanWorkflow Workflow { get; }

    public ObservableCollection<DriveCardViewModel> Drives { get; } = [];

    public IReadOnlyList<RiskLevelInfo> RiskLevels { get; } = RiskLevelInfo.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecycleBinText), nameof(RecycleBinDetail), nameof(HasRecycleBinItems))]
    public partial long RecycleBinBytes { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecycleBinText), nameof(RecycleBinDetail), nameof(HasRecycleBinItems))]
    public partial long RecycleBinItems { get; private set; }

    public bool HasRecycleBinItems => RecycleBinItems > 0;

    public string RecycleBinText => RecycleBinItems > 0 ? Format.Bytes(RecycleBinBytes) : "Boş";

    public string RecycleBinDetail => RecycleBinItems > 0
        ? $"{Format.Count(RecycleBinItems, "öğe")}. Boşaltınca bu alan diskte açılır; içindekiler kalıcı olarak silinir."
        : "Sildiğin dosyalar burada bekler; boşaltılana kadar diskte yer kaplar.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRunningApps), nameof(RunningAppsText))]
    public partial IReadOnlyList<KnownApp> RunningApps { get; private set; } = [];

    public bool HasRunningApps => RunningApps.Count > 0;

    public string RunningAppsText => $"Açık: {string.Join(", ", RunningApps.Select(a => a.Name))}";

    public int SelectedDriveCount => Drives.Count(d => d.IsSelected);

    public string ScanButtonText => SelectedDriveCount switch
    {
        0 => "Taranacak disk seç",
        1 => $"{Drives.First(d => d.IsSelected).Letter} diskini tara",
        var n => $"Seçili {n} diski tara",
    };

    public bool HasResults => _results.HasResults;

    public IReadOnlyList<LevelSummary> LevelSummaries =>
        [.. _results.LevelFilters.Select(f => new LevelSummary(f.Info, f.TotalText, f.HasItems ? string.Empty : "bulunmadı"))];

    public string ResultsSummary => _results.ScanSummary;

    public string ReadyToCleanText
    {
        get
        {
            var ready = _results.AllLeaves.Where(l => l.IsSelectable && l.Level <= RiskLevel.Regenerable).Sum(l => l.Size);
            return $"Seviye 1-2'de güvenle temizlenebilir: {Format.Bytes(ready)}";
        }
    }

    public string? LastError => Workflow.State == WorkflowState.Failed ? $"Tarama tamamlanamadı: {Workflow.LastError}" : null;

    public override void OnNavigatedTo()
    {
        Refresh();
        StartWatchingApps();
    }

    public override void OnNavigatedFrom()
    {
        _appsWatch?.Cancel();
        _appsWatch = null;
    }

    [RelayCommand]
    private void Refresh()
    {
        RefreshDrives();
        RefreshRecycleBin();
        RefreshApps();
    }

    private void RefreshDrives()
    {
        var selected = Drives.Where(d => d.IsSelected).Select(d => d.Root).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var first = Drives.Count == 0;
        Drives.Clear();
        foreach (var drive in _drives.GetDrives())
        {
            var card = new DriveCardViewModel(drive, OnDriveSelectionChanged);
            card.IsSelected = first ? drive.DriveType == System.IO.DriveType.Fixed : selected.Contains(drive.Root);
            Drives.Add(card);
        }

        OnDriveSelectionChanged();
    }

    private void RefreshRecycleBin()
    {
        long bytes = 0;
        long items = 0;
        foreach (var card in Drives)
        {
            var bin = _recycleBin.Query(card.Root);
            card.RecycleBinBytes = bin?.Size ?? 0;
            card.RecycleBinItems = bin?.Items ?? 0;
            bytes += card.RecycleBinBytes;
            items += card.RecycleBinItems;
        }

        RecycleBinBytes = bytes;
        RecycleBinItems = items;
        EmptyRecycleBinCommand.NotifyCanExecuteChanged();
    }

    private void RefreshApps() => RunningApps = _apps.FindRunning();

    private void StartWatchingApps()
    {
        _appsWatch?.Cancel();
        var watch = new CancellationTokenSource();
        _appsWatch = watch;
        _ = WatchAppsAsync(watch.Token);
    }

    private async Task WatchAppsAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(AppsRefreshInterval);
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                RefreshApps();
            }
        }
        catch (OperationCanceledException)
        {
            // Left the dashboard.
        }
    }

    private void OnDriveSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedDriveCount));
        OnPropertyChanged(nameof(ScanButtonText));
        ScanDrivesCommand.NotifyCanExecuteChanged();
    }

    // ================================================================== scanning

    private bool CanScanDrives => SelectedDriveCount > 0 && CanStartScan;

    private bool CanStartScan => !Workflow.IsRunning && !_runner.IsRunning;

    [RelayCommand(CanExecute = nameof(CanScanDrives))]
    private Task ScanDrivesAsync() =>
        ScanAsync([.. Drives.Where(d => d.IsSelected).Select(d => d.Root)], wholeDrives: true);

    [RelayCommand(CanExecute = nameof(CanStartScan))]
    private Task ScanFolderAsync()
    {
        var folder = _dialogs.PickFolder("Taranacak klasörü seç");
        return folder is null ? Task.CompletedTask : ScanAsync([folder], wholeDrives: false);
    }

    private async Task ScanAsync(IReadOnlyList<string> roots, bool wholeDrives)
    {
        var outcome = await Workflow.RunAsync(roots, wholeDrives);
        if (outcome is not null)
        {
            _navigation.NavigateTo(_results);
        }
        else if (Workflow.State == WorkflowState.Failed)
        {
            OnPropertyChanged(nameof(LastError));
        }
    }

    [RelayCommand]
    private void Pause() => Workflow.Pause();

    [RelayCommand]
    private void Resume() => Workflow.Resume();

    [RelayCommand]
    private void CancelScan() => Workflow.Cancel();

    [RelayCommand]
    private void ViewResults() => _navigation.NavigateTo(_results);

    // ================================================================== Recycle Bin

    [RelayCommand]
    private void OpenRecycleBin() => _shell.OpenRecycleBin();

    private bool CanEmptyRecycleBin => HasRecycleBinItems && CanStartScan;

    /// <summary>Empties the Recycle Bins through the normal cleanup path (confirmation, audit log).</summary>
    [RelayCommand(CanExecute = nameof(CanEmptyRecycleBin))]
    private async Task EmptyRecycleBinAsync()
    {
        var bins = Drives.Where(d => d.HasRecycleBinItems).Select(d => new CleanupCandidate
        {
            Path = d.Root,
            Kind = CandidateKind.RecycleBin,
            Category = CleanupCategory.RecycleBin,
            Level = RiskLevel.Safe,
            RuleId = "recycle-bin",
            Title = $"Geri Dönüşüm Kutusu ({d.Letter})",
            Size = d.RecycleBinBytes,
            FileCount = d.RecycleBinItems,
        }).ToList();

        try
        {
            await _runner.RunAsync(new CleanupPlan { Items = bins });
        }
        finally
        {
            RefreshRecycleBin();
        }
    }

    private void OnWorkflowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ScanWorkflow.State) or nameof(ScanWorkflow.IsRunning))
        {
            NotifyCommands();
            OnPropertyChanged(nameof(LastError));
        }
    }

    private void OnResultsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ResultsViewModel.HasResults) or nameof(ResultsViewModel.ScanSummary)
            or nameof(ResultsViewModel.FoundNothing) or nameof(ResultsViewModel.SelectedCount))
        {
            OnPropertyChanged(nameof(HasResults));
            OnPropertyChanged(nameof(LevelSummaries));
            OnPropertyChanged(nameof(ResultsSummary));
            OnPropertyChanged(nameof(ReadyToCleanText));
        }
    }

    private void NotifyCommands()
    {
        ScanDrivesCommand.NotifyCanExecuteChanged();
        ScanFolderCommand.NotifyCanExecuteChanged();
        EmptyRecycleBinCommand.NotifyCanExecuteChanged();
    }
}
