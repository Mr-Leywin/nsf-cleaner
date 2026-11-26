using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Config;
using NsfCleaner.Core.Deletion;
using NsfCleaner.Core.Exclusions;
using NsfCleaner.Core.Models;
using NsfCleaner.Core.Paths;
using NsfCleaner.Core.Protection;
using NsfCleaner.UI.Helpers;
using NsfCleaner.UI.Services;
using NsfCleaner.UI.ViewModels.Dialogs;
using NsfCleaner.UI.ViewModels.Results;
using static NsfCleaner.Core.Paths.PathComparison;

namespace NsfCleaner.UI.ViewModels;

public enum ResultSort
{
    Size,
    Date,
    Name,
}

/// <summary>A level toggle of the filter bar ("Seviye 1 · 3,09 GB").</summary>
public sealed partial class LevelFilterViewModel(ResultsViewModel owner, RiskLevelInfo info) : ObservableObject
{
    public RiskLevelInfo Info { get; } = info;

    [ObservableProperty]
    public partial bool IsActive { get; set; } = true;

    [ObservableProperty]
    public partial string TotalText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasItems { get; set; }

    partial void OnIsActiveChanged(bool value) => owner.OnFilterChanged();
}

/// <summary>
/// The results screen: everything the last scan found, grouped by risk level and category,
/// with selection, filters, lock handling, duplicate keepers and the cleanup bar.
/// </summary>
public sealed partial class ResultsViewModel : PageViewModel
{
    private readonly ScanWorkflow _workflow;
    private readonly SettingsService _settings;
    private readonly SystemPaths _paths;
    private readonly ProtectionGuard _guard;
    private readonly CleanupRunner _runner;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly INavigationService _navigation;
    private readonly TimeProvider _time;

    private readonly List<LevelHeaderRow> _levels = [];
    private readonly List<LockOverride> _lifted = [];
    private ScanOutcome? _outcome;
    private DateTime _now;
    private bool _loading;
    private int _bulk;
    private bool _selectionDirty;

    public ResultsViewModel(
        ScanWorkflow workflow,
        SettingsService settings,
        SystemPaths paths,
        ProtectionGuard guard,
        CleanupRunner runner,
        IDialogService dialogs,
        IShellService shell,
        INavigationService navigation,
        TimeProvider time)
    {
        _workflow = workflow;
        _settings = settings;
        _paths = paths;
        _guard = guard;
        _runner = runner;
        _dialogs = dialogs;
        _shell = shell;
        _navigation = navigation;
        _time = time;

        LevelFilters = [.. RiskLevelInfo.All.Select(info => new LevelFilterViewModel(this, info))];
        Mode = settings.Current.Cleanup.DefaultMode;

        _workflow.Completed += (_, outcome) => Load(outcome);
        _workflow.PropertyChanged += OnBusyChanged;
        _runner.PropertyChanged += OnBusyChanged;
    }

    public override string Title => "Sonuçlar";

    public override string Description => "Bulunanları risk seviyesine göre incele, seç ve güvenle temizle.";

    public override string IconGlyph => "\uE8FD";

    /// <summary>The rows currently shown (levels, categories and expanded items, filtered).</summary>
    public BulkObservableCollection<ResultRow> Rows { get; } = [];

    public IReadOnlyList<LevelFilterViewModel> LevelFilters { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedDeletionText), nameof(SelectedLevelInfo))]
    public partial ResultRow? SelectedRow { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearching))]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowSelectedOnly { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSortBySize), nameof(IsSortByDate), nameof(IsSortByName))]
    public partial ResultSort Sort { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRecycleMode), nameof(IsPermanentMode), nameof(ModeHint), nameof(CleanButtonText), nameof(SelectedDeletionText))]
    public partial DeleteMode Mode { get; set; }

    [ObservableProperty]
    public partial string? StatusMessage { get; set; }

    public bool IsSearching => !string.IsNullOrWhiteSpace(SearchText);

    public bool IsSortBySize { get => Sort == ResultSort.Size; set { if (value) Sort = ResultSort.Size; } }

    public bool IsSortByDate { get => Sort == ResultSort.Date; set { if (value) Sort = ResultSort.Date; } }

    public bool IsSortByName { get => Sort == ResultSort.Name; set { if (value) Sort = ResultSort.Name; } }

    public bool IsRecycleMode { get => Mode == DeleteMode.RecycleBin; set { if (value) Mode = DeleteMode.RecycleBin; } }

    public bool IsPermanentMode { get => Mode == DeleteMode.Permanent; set { if (value) Mode = DeleteMode.Permanent; } }

    public bool HasResults => _outcome is not null;

    /// <summary>A scan finished but found nothing to offer.</summary>
    public bool FoundNothing => HasResults && !AllLeaves.Any();

    public bool HasVisibleRows => Rows.Count > 0;

    public string ScanSummary => _outcome is not { } o
        ? string.Empty
        : $"{string.Join(", ", o.Roots)} · {Format.Count(o.Scan.FileCount, "dosya")} · {Format.Bytes(o.Scan.TotalBytes)} · {Format.DateTime(o.FinishedUtc)}";

    public int SelectedCount { get; private set; }

    public long SelectedBytes { get; private set; }

    public bool HasSelection => SelectedCount > 0;

    public string SelectionText => SelectedCount == 0
        ? "Hiçbir öğe seçili değil"
        : $"{Format.Count(SelectedCount, "öğe")} seçili";

    public string SelectedBytesText => Format.Bytes(SelectedBytes);

    public bool IsBusy => _workflow.IsRunning || _runner.IsRunning;

    public string CleanButtonText => Mode == DeleteMode.Permanent ? "Kalıcı olarak sil" : "Temizle";

    public string ModeHint
    {
        get
        {
            var text = Mode == DeleteMode.Permanent
                ? "Seçilenler kalıcı olarak silinir; geri alınamaz."
                : _settings.Current.Cleanup.DeleteCachesPermanently
                    ? "Seviye 1-2 öğeler ayarın gereği kalıcı silinir, diğerleri Geri Dönüşüm Kutusuna taşınır."
                    : "Seçilenler Geri Dönüşüm Kutusuna taşınır; geri alabilirsin. Alan, kutu boşaltılınca açılır.";
            return SelectedLeaves.Any(l => l.Candidate.Kind == CandidateKind.RecycleBin)
                ? text + " Geri Dönüşüm Kutusu boşaltılır."
                : text;
        }
    }

    public RiskLevelInfo? SelectedLevelInfo => SelectedRow switch
    {
        CandidateRow c => RiskLevelInfo.All.First(i => i.Level == c.Level),
        CategoryRow c => c.Parent.Info,
        LevelHeaderRow l => l.Info,
        DuplicateGroupRow or KeeperRow => RiskLevelInfo.All.First(i => i.Level == RiskLevel.Review),
        _ => null,
    };

    /// <summary>What deleting the selected row would do, in plain words.</summary>
    public string? SelectedDeletionText => SelectedRow is CandidateRow row ? DescribeDeletion(row) : null;

    internal IEnumerable<CandidateRow> AllLeaves => _levels.SelectMany(l => l.Leaves);

    private IEnumerable<CandidateRow> SelectedLeaves => AllLeaves.Where(l => l.IsSelected);

    private IEnumerable<DuplicateGroupRow> AllDuplicateGroups =>
        _levels.SelectMany(l => l.Categories).SelectMany(c => c.Children).OfType<DuplicateGroupRow>();

    /// <summary>Locks the user lifted in this session (for the cleanup request).</summary>
    public IReadOnlyList<LockOverride> LiftedLocks => _lifted;

    // ================================================================== loading

    public void Load(ScanOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        _loading = true;
        try
        {
            _outcome = outcome;
            _now = _time.GetUtcNow().UtcDateTime;
            _lifted.Clear();
            _levels.Clear();
            StatusMessage = null;
            SelectedRow = null;

            var groups = outcome.Report.DuplicateGroups.ToDictionary(g => g.Id);
            foreach (var info in RiskLevelInfo.All)
            {
                var level = new LevelHeaderRow(this, info) { IsExpanded = true };
                foreach (var byCategory in outcome.Report.Candidates.Where(c => c.Level == info.Level).GroupBy(c => c.Category))
                {
                    var category = new CategoryRow(this, level, byCategory.Key) { IsExpanded = info.Level == RiskLevel.Protected };
                    foreach (var candidate in byCategory.Where(c => c.DuplicateGroupId is null || !groups.ContainsKey(c.DuplicateGroupId)))
                    {
                        category.Children.Add(new CandidateRow(this, candidate, 2, _now) { Category = category });
                    }

                    foreach (var byGroup in byCategory.Where(c => c.DuplicateGroupId is not null && groups.ContainsKey(c.DuplicateGroupId)).GroupBy(c => c.DuplicateGroupId!))
                    {
                        var group = groups[byGroup.Key];
                        var keeperFile = group.Files.FirstOrDefault(f => f.IsSuggestedKeeper) ?? group.Files[0];
                        var row = new DuplicateGroupRow(this, category, group, new KeeperRow(this, null, keeperFile, _now)) { IsExpanded = true };
                        row.Keeper.Group = row;
                        row.Copies.AddRange(byGroup.Select(c => new CandidateRow(this, c, 3, _now) { Category = category, DuplicateGroup = row }));
                        category.Children.Add(row);
                    }

                    level.Categories.Add(category);
                }

                _levels.Add(level);
            }

            SortAll();
        }
        finally
        {
            _loading = false;
        }

        Rebuild();
        RefreshTotals();
        OnPropertyChanged(nameof(HasResults));
        OnPropertyChanged(nameof(ScanSummary));
    }

    // ================================================================== filtering and rows

    /// <summary>The item is in the current level filter and search (selection-only aside).</summary>
    public bool InScope(CandidateRow leaf)
    {
        if (!LevelFilters.First(f => f.Info.Level == leaf.Level).IsActive)
        {
            return false;
        }

        var query = SearchText.Trim();
        return query.Length == 0
            || Format.Contains(leaf.Name, query)
            || Format.Contains(leaf.Path, query)
            || Format.Contains(leaf.Reason, query);
    }

    /// <summary>The item is shown with the current filters.</summary>
    public bool Passes(CandidateRow leaf) => InScope(leaf) && (!ShowSelectedOnly || leaf.IsSelected);

    internal void OnFilterChanged() => Rebuild();

    partial void OnSearchTextChanged(string value) => Rebuild();

    partial void OnShowSelectedOnlyChanged(bool value) => Rebuild();

    partial void OnSortChanged(ResultSort value)
    {
        SortAll();
        Rebuild();
    }

    private void Rebuild()
    {
        if (_loading)
        {
            return;
        }

        var selected = SelectedRow;
        var rows = new List<ResultRow>();
        foreach (var level in _levels)
        {
            if (!level.Categories.Any(c => c.Leaves.Any(Passes)))
            {
                continue;
            }

            rows.Add(level);
            if (level.IsExpanded || IsSearching)
            {
                rows.AddRange(ChildRows(level));
            }
        }

        Rows.ReplaceAll(rows);
        SelectedRow = selected is not null && rows.Contains(selected) ? selected : null;
        RefreshGroups();
        OnPropertyChanged(nameof(HasVisibleRows));
        OnPropertyChanged(nameof(FoundNothing));
    }

    private List<ResultRow> ChildRows(GroupRow row)
    {
        var rows = new List<ResultRow>();
        switch (row)
        {
            case LevelHeaderRow level:
                foreach (var category in level.Categories.Where(c => c.Leaves.Any(Passes)))
                {
                    rows.Add(category);
                    if (category.IsExpanded || IsSearching)
                    {
                        rows.AddRange(ChildRows(category));
                    }
                }

                break;

            case CategoryRow category:
                foreach (var child in category.Children)
                {
                    if (child is CandidateRow item && Passes(item))
                    {
                        rows.Add(item);
                    }
                    else if (child is DuplicateGroupRow group && group.Copies.Any(Passes))
                    {
                        rows.Add(group);
                        if (group.IsExpanded || IsSearching)
                        {
                            rows.AddRange(ChildRows(group));
                        }
                    }
                }

                break;

            case DuplicateGroupRow group:
                rows.Add(group.Keeper);
                rows.AddRange(group.Copies.Where(Passes));
                break;
        }

        return rows;
    }

    internal void OnExpansionChanged(GroupRow row)
    {
        if (_loading || IsSearching)
        {
            return;
        }

        var index = Rows.IndexOf(row);
        if (index < 0)
        {
            return;
        }

        if (row.IsExpanded)
        {
            Rows.InsertRange(index + 1, ChildRows(row));
        }
        else
        {
            var end = index + 1;
            while (end < Rows.Count && Rows[end].Depth > row.Depth)
            {
                end++;
            }

            Rows.RemoveRange(index + 1, end - index - 1);
        }
    }

    private void SortAll()
    {
        foreach (var category in _levels.SelectMany(l => l.Categories))
        {
            foreach (var group in category.Children.OfType<DuplicateGroupRow>())
            {
                SortItems(group.Copies);
            }

            var items = category.Children.OfType<CandidateRow>().ToList();
            SortItems(items);
            var groups = category.Children.OfType<DuplicateGroupRow>().OrderByDescending(g => g.Group.WastedBytes).ToList();
            category.Children.Clear();
            category.Children.AddRange(items);
            category.Children.AddRange(groups);
        }

        foreach (var level in _levels)
        {
            level.Categories.Sort((a, b) => b.TotalSize.CompareTo(a.TotalSize));
        }
    }

    private void SortItems(List<CandidateRow> items)
    {
        Comparison<CandidateRow> comparison = Sort switch
        {
            ResultSort.Date => (a, b) => Nullable.Compare(a.Candidate.LastWriteTimeUtc, b.Candidate.LastWriteTimeUtc),
            ResultSort.Name => (a, b) => string.Compare(a.Name, b.Name, Format.Culture, System.Globalization.CompareOptions.IgnoreCase),
            _ => (a, b) => b.Size.CompareTo(a.Size),
        };
        items.Sort(comparison);
    }

    // ================================================================== selection

    internal void OnItemSelectionChanged(CandidateRow row)
    {
        if (_bulk > 0)
        {
            _selectionDirty = true;
            return;
        }

        row.DuplicateGroup?.RefreshSelection();
        row.Category?.RefreshSelection();
        row.Category?.Parent.RefreshSelection();
        UpdateSelectionTotals();
    }

    internal void SetSelection(GroupRow group, bool selected)
    {
        using (Bulk())
        {
            foreach (var leaf in group.Leaves.Where(InScope))
            {
                _selectionDirty |= leaf.SetSelectedSilently(selected);
            }
        }
    }

    private BulkScope Bulk()
    {
        _bulk++;
        return new BulkScope(this);
    }

    private void EndBulk()
    {
        if (--_bulk == 0 && _selectionDirty)
        {
            _selectionDirty = false;
            RefreshGroups();
            UpdateSelectionTotals();
        }
    }

    private void RefreshGroups()
    {
        foreach (var level in _levels)
        {
            level.RefreshSelection();
            foreach (var category in level.Categories)
            {
                category.RefreshSelection();
                foreach (var group in category.Children.OfType<DuplicateGroupRow>())
                {
                    group.RefreshSelection();
                }
            }
        }
    }

    private void RefreshTotals()
    {
        foreach (var level in _levels)
        {
            level.RefreshTotals();
            foreach (var category in level.Categories)
            {
                category.RefreshTotals();
                foreach (var group in category.Children.OfType<DuplicateGroupRow>())
                {
                    group.RefreshTotals();
                }
            }
        }

        foreach (var filter in LevelFilters)
        {
            var leaves = _levels.First(l => l.Level == filter.Info.Level).Leaves.ToList();
            filter.HasItems = leaves.Count > 0;
            filter.TotalText = Format.Bytes(leaves.Sum(l => l.Size));
        }

        UpdateSelectionTotals();
        OnPropertyChanged(nameof(FoundNothing));
    }

    private void UpdateSelectionTotals()
    {
        var count = 0;
        long bytes = 0;
        foreach (var leaf in SelectedLeaves)
        {
            count++;
            bytes += leaf.Size;
        }

        SelectedCount = count;
        SelectedBytes = bytes;
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedBytes));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(SelectedBytesText));
        OnPropertyChanged(nameof(ModeHint));
        PreviewCommand.NotifyCanExecuteChanged();
        CleanCommand.NotifyCanExecuteChanged();
    }

    // ================================================================== cleanup

    private bool CanClean => HasSelection && !IsBusy;

    /// <summary>The selection as a cleanup plan (with the user's lifted locks and duplicate keepers).</summary>
    public CleanupPlan BuildPlan() => new()
    {
        Items = [.. SelectedLeaves.Select(l => l.Candidate)],
        DuplicateGroups = [.. AllDuplicateGroups.Select(g => g.ToGroup())],
        Mode = Mode,
        DeleteCachesPermanently = _settings.Current.Cleanup.DeleteCachesPermanently,
        UnlockedItems = [.. _lifted],
    };

    [RelayCommand(CanExecute = nameof(CanClean))]
    private async Task PreviewAsync()
    {
        var result = await _runner.PreviewAsync(BuildPlan());
        if (result is not null)
        {
            ApplyResult(result);
        }
    }

    [RelayCommand(CanExecute = nameof(CanClean))]
    private async Task CleanAsync()
    {
        var result = await _runner.RunAsync(BuildPlan());
        if (result is not null)
        {
            ApplyResult(result);
        }
    }

    /// <summary>Takes cleaned items off the list and notes why the others are still there.</summary>
    internal void ApplyResult(CleanupResult result)
    {
        if (result.DryRun)
        {
            return;
        }

        var rows = AllLeaves.ToDictionary<CandidateRow, CleanupCandidate, CandidateRow>(l => l.Candidate, l => l, ReferenceEqualityComparer.Instance);
        using (Bulk())
        {
            foreach (var item in result.Items)
            {
                if (!rows.TryGetValue(item.Candidate, out var row))
                {
                    continue;
                }

                switch (item.Outcome)
                {
                    case CleanupOutcome.Recycled:
                    case CleanupOutcome.Deleted:
                        Remove(row);
                        break;
                    case CleanupOutcome.PartiallyCleaned:
                        row.ShrinkBy(item.Bytes);
                        _selectionDirty |= row.SetSelectedSilently(false);
                        row.StatusNote = $"Kısmen temizlendi: {item.Reason}";
                        break;
                    case CleanupOutcome.Skipped:
                        _selectionDirty |= row.SetSelectedSilently(false);
                        row.StatusNote = $"Atlandı: {item.Reason}";
                        break;
                    case CleanupOutcome.Failed:
                        _selectionDirty |= row.SetSelectedSilently(false);
                        row.StatusNote = $"Silinemedi: {item.Reason}";
                        break;
                }
            }

            _selectionDirty = true;
        }

        Rebuild();
        RefreshTotals();
    }

    private void Remove(CandidateRow row)
    {
        _lifted.RemoveAll(o => AreEqual(o.Path, row.Path));
        if (row.DuplicateGroup is { } group)
        {
            group.Copies.Remove(row);
            if (group.Copies.Count == 0)
            {
                group.Parent.Children.Remove(group);
            }
        }
        else
        {
            row.Category?.Children.Remove(row);
        }

        if (row.Category is { } category && category.Children.Count == 0)
        {
            category.Parent.Categories.Remove(category);
        }
    }

    // ================================================================== locks and exclusions

    [RelayCommand]
    private async Task LiftLockAsync(CandidateRow? row)
    {
        if (row is null || !row.CanLift || row.Candidate.Lock is not { } match)
        {
            return;
        }

        var what = row.Candidate.Kind == CandidateKind.File ? "dosyanın" : "klasörün";
        var choice = await _dialogs.ShowAsync(new MessageDialogViewModel
        {
            Title = "Kilidi kaldır",
            Tone = DialogTone.Warning,
            Message = $"\"{row.Name}\" şu korumanın altında: {row.LockLabel}. Yalnızca bu {what} kilidini bu temizlik için kaldırmak istiyor musun?",
            Bullets =
            [
                $"{row.LockLabel} içindeki diğer her şey korunmaya devam eder.",
                "Bu karar kaydedilmez: yeni bir taramada öğe yine kilitli gelir.",
                "Öğe silinmeden hemen önce yeniden denetlenir; sistem koruması (Seviye 4) hiçbir zaman kaldırılamaz.",
            ],
            PrimaryText = "Kilidi kaldır ve seç",
            SecondaryText = "Vazgeç",
        });
        if (choice != DialogChoice.Primary)
        {
            return;
        }

        _lifted.Add(new LockOverride(row.Path, match.Rule.Id));
        ReevaluateLocks();
        if (row.IsSelectable)
        {
            row.IsSelected = true;
            StatusMessage = $"Kilit kaldırıldı ve seçildi: {row.Name}";
        }
        else
        {
            StatusMessage = $"\"{row.Name}\" başka bir kuralla da kilitli ({row.LockLabel}).";
        }
    }

    [RelayCommand]
    private void RestoreLock(CandidateRow? row)
    {
        if (row is null || _lifted.RemoveAll(o => AreEqual(o.Path, row.Path)) == 0)
        {
            return;
        }

        ReevaluateLocks();
        StatusMessage = $"Kilit geri kondu: {row.Name}";
    }

    [RelayCommand]
    private void ExcludeItem(CandidateRow? row)
    {
        if (row is { CanExcludeItem: true })
        {
            var kind = row.Candidate.Kind == CandidateKind.File ? ExclusionKind.File : ExclusionKind.Folder;
            AddExclusion(kind, row.Path, ExclusionMode.LockDeletion, row.Name);
        }
    }

    [RelayCommand]
    private void ExcludeFolder(CandidateRow? row)
    {
        if (row is { CanExcludeFolder: true } && Path.GetDirectoryName(row.Path.TrimEnd('\\')) is { } folder)
        {
            AddExclusion(ExclusionKind.Folder, folder, ExclusionMode.LockDeletion, row.FolderName);
        }
    }

    [RelayCommand]
    private void SkipFolder(CandidateRow? row)
    {
        if (row is { CanExcludeFolder: true } && Path.GetDirectoryName(row.Path.TrimEnd('\\')) is { } folder)
        {
            AddExclusion(ExclusionKind.Folder, folder, ExclusionMode.SkipScan, row.FolderName);
        }
    }

    private void AddExclusion(ExclusionKind kind, string value, ExclusionMode mode, string label)
    {
        var rule = new ExclusionRule { Kind = kind, Value = value, Mode = mode, Label = label };
        if (!ExclusionRuleValidator.TryNormalizeUserRule(rule, out var normalized, out var error))
        {
            StatusMessage = $"İstisna eklenemedi: {error}";
            return;
        }

        var existing = _settings.Current.Exclusions.UserRules.FirstOrDefault(r =>
            r.Kind == normalized.Kind && r.Mode == normalized.Mode && AreEqual(r.Value, normalized.Value));
        if (existing is not null)
        {
            StatusMessage = $"\"{label}\" zaten istisnalarda.";
            return;
        }

        try
        {
            _settings.Update(s => s with { Exclusions = s.Exclusions with { UserRules = [.. s.Exclusions.UserRules, normalized] } });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = $"Ayarlar kaydedilemedi: {ex.Message}";
            return;
        }

        // A new exclusion wins over a lock the user lifted earlier for the same item.
        _lifted.RemoveAll(o => IsSameOrUnder(o.Path, normalized.Value));
        ReevaluateLocks();
        StatusMessage = mode == ExclusionMode.SkipScan
            ? $"\"{label}\" sonraki taramalarda atlanacak ve silinmeyecek. İstisnalar sayfasından kaldırabilirsin."
            : $"\"{label}\" artık silinmeye karşı kilitli. İstisnalar sayfasından kaldırabilirsin.";
    }

    /// <summary>Applies the current exclusions and the lifted locks to every listed item.</summary>
    private void ReevaluateLocks()
    {
        var locks = CandidateLocks.FromSettings(_settings.Current, _paths, _lifted);
        using (Bulk())
        {
            foreach (var leaf in AllLeaves.Where(l => !l.IsProtected).ToList())
            {
                var match = locks.Find(leaf.Candidate);
                var lifted = match is null && locks.IsLifted(leaf.Path, leaf.Candidate.Kind);
                if (!SameLock(match, leaf.Candidate.Lock) || lifted != leaf.IsLiftedByUser)
                {
                    var wasSelected = leaf.IsSelected;
                    leaf.Update(leaf.Candidate with { Lock = match }, lifted);
                    _selectionDirty |= wasSelected != leaf.IsSelected;
                }
            }

            _selectionDirty = true;
        }

        OnPropertyChanged(nameof(SelectedDeletionText));
    }

    private static bool SameLock(ExclusionMatch? a, ExclusionMatch? b) =>
        a is null ? b is null : b is not null && a.Rule.Id == b.Rule.Id && a.Type == b.Type && a.Mode == b.Mode;

    // ================================================================== duplicates

    [RelayCommand]
    private void KeepThisCopy(CandidateRow? row)
    {
        if (row?.DuplicateGroup is not { } group)
        {
            return;
        }

        var keptFile = group.Group.Files.FirstOrDefault(f => AreEqual(f.Path, row.Path));
        if (keptFile is null)
        {
            return;
        }

        // The previous keeper becomes an ordinary copy, checked like any other candidate.
        var old = group.Keeper;
        var verdict = _guard.Evaluate(old.Path);
        var candidate = row.Candidate with
        {
            Path = old.Path,
            LastWriteTimeUtc = old.File.LastWriteTimeUtc,
            LastAccessTimeUtc = null,
            Lock = null,
            Protection = verdict.IsProtected ? verdict.Reason : ProtectionReason.None,
        };
        _lifted.RemoveAll(o => AreEqual(o.Path, row.Path));
        candidate = candidate with { Lock = CandidateLocks.FromSettings(_settings.Current, _paths, _lifted).Find(candidate) };

        var index = group.Copies.IndexOf(row);
        group.Copies[index] = new CandidateRow(this, candidate, 3, _now) { Category = group.Parent, DuplicateGroup = group };
        group.Keeper = new KeeperRow(this, group, keptFile, _now);
        SortItems(group.Copies);

        Rebuild();
        RefreshTotals();
        SelectedRow = group.Keeper;
        StatusMessage = $"Artık bu kopya kalacak: {row.Path}";
    }

    // ================================================================== rows: shell, keyboard, expansion

    [RelayCommand]
    private void ShowInExplorer(object? row)
    {
        if (PathOf(row) is { } path)
        {
            _shell.ShowInExplorer(path);
        }
    }

    [RelayCommand]
    private void CopyPath(object? row)
    {
        if (PathOf(row) is { } path)
        {
            _shell.CopyToClipboard(path);
            StatusMessage = "Yol panoya kopyalandı.";
        }
    }

    private static string? PathOf(object? row) => row switch
    {
        CandidateRow { HasLocation: true } c => c.Path,
        KeeperRow k => k.Path,
        _ => null,
    };

    [RelayCommand]
    private void ToggleExpand(GroupRow? row)
    {
        row ??= SelectedRow as GroupRow;
        if (row is not null)
        {
            row.IsExpanded = !row.IsExpanded;
        }
    }

    [RelayCommand]
    private void ToggleCurrent()
    {
        switch (SelectedRow)
        {
            case CandidateRow item:
                item.IsSelected = !item.IsSelected;
                break;
            case GroupRow group:
                group.IsChecked = group.IsChecked != true;
                break;
        }
    }

    [RelayCommand]
    private void SelectGroup(GroupRow? row)
    {
        if (row is not null)
        {
            row.IsChecked = true;
        }
    }

    [RelayCommand]
    private void ClearGroup(GroupRow? row)
    {
        if (row is not null)
        {
            row.IsChecked = false;
        }
    }

    [RelayCommand]
    private void ExpandAll() => SetExpansion(true);

    [RelayCommand]
    private void CollapseAll() => SetExpansion(false);

    private void SetExpansion(bool expanded)
    {
        _loading = true;
        foreach (var category in _levels.SelectMany(l => l.Categories))
        {
            category.IsExpanded = expanded;
        }

        _loading = false;
        Rebuild();
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    [RelayCommand]
    private void GoToDashboard() => _navigation.NavigateTo<DashboardViewModel>();

    [RelayCommand]
    private void DismissStatus() => StatusMessage = null;

    private string DescribeDeletion(CandidateRow row)
    {
        if (row.IsProtected)
        {
            return "Silinemez: Windows ya da kurulu programlar için gerekli.";
        }

        if (row.IsLocked)
        {
            return "Kilitli olduğu için temizlikte atlanır.";
        }

        var plan = new CleanupPlan { Items = [], Mode = Mode, DeleteCachesPermanently = _settings.Current.Cleanup.DeleteCachesPermanently };
        var method = plan.IsPermanent(row.Candidate)
            ? "kalıcı olarak silinir (geri alınamaz)."
            : "Geri Dönüşüm Kutusuna taşınır (geri alabilirsin).";

        return row.Candidate.Kind switch
        {
            CandidateKind.RecycleBin => "Kutu boşaltılır: içindeki öğeler kalıcı olarak silinir.",
            CandidateKind.FolderContents => $"Klasörün kendisi kalır; içindeki {DescribeFilter(row.Candidate.Filter)} {method}",
            CandidateKind.Folder => $"Klasör, içindekilerle birlikte {method}",
            _ => $"Dosya {method}",
        };
    }

    private static string DescribeFilter(ContentFilter? filter)
    {
        if (filter is null)
        {
            return "her şey";
        }

        var parts = new List<string>();
        if (filter.MinAge is { } age)
        {
            parts.Add($"{(int)age.TotalDays} günden eski");
        }

        if (filter.Extensions.Count > 0)
        {
            parts.Add(string.Join(", ", filter.Extensions));
        }

        if (filter.NamePatterns.Count > 0)
        {
            parts.Add(string.Join(", ", filter.NamePatterns));
        }

        return parts.Count == 0 ? "dosyalar" : string.Join(" ", parts) + " dosyalar";
    }

    private void OnBusyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ScanWorkflow.IsRunning) or nameof(ScanWorkflow.State) or nameof(CleanupRunner.IsRunning))
        {
            OnPropertyChanged(nameof(IsBusy));
            PreviewCommand.NotifyCanExecuteChanged();
            CleanCommand.NotifyCanExecuteChanged();
            RescanCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRescan))]
    private async Task RescanAsync()
    {
        if (_outcome is { } outcome && await _workflow.RunAsync(outcome.Roots, outcome.WholeDrives) is not null)
        {
            _navigation.NavigateTo(this);
        }
    }

    private bool CanRescan => HasResults && !IsBusy;

    private readonly struct BulkScope(ResultsViewModel owner) : IDisposable
    {
        public void Dispose() => owner.EndBulk();
    }
}
