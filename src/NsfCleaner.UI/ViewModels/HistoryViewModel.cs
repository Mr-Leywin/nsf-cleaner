using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Config;
using NsfCleaner.Core.Deletion;
using NsfCleaner.UI.Helpers;
using NsfCleaner.UI.Services;
using NsfCleaner.UI.ViewModels.Dialogs;

namespace NsfCleaner.UI.ViewModels;

/// <summary>One past cleanup (or simulation) in the history list.</summary>
public sealed class HistorySessionViewModel(AuditSessionInfo info, DateTime nowUtc)
{
    public AuditSessionInfo Info { get; } = info;

    public string FilePath => Info.FilePath;

    public bool IsDryRun => Info.DryRun;

    public string DateText => Format.DateTime(Info.Time.UtcDateTime);

    public string AgeText => Format.Age(Info.Time.UtcDateTime, nowUtc);

    public string ModeText => Info.DryRun
        ? "Simülasyon"
        : Info.Session?.Mode == DeleteMode.Permanent
            ? "Kalıcı silme"
            : Info.Session?.DeleteCachesPermanently == true
                ? "Geri Dönüşüm Kutusu · önbellekler kalıcı"
                : "Geri Dönüşüm Kutusu";

    public string BytesText => Format.Bytes(Info.TotalBytes);

    public string BytesCaption => Info.DryRun ? "temizlenecekti" : "temizlendi";

    public int Cleaned => Info.Count(CleanupOutcome.Recycled) + Info.Count(CleanupOutcome.Deleted) + Info.Count(CleanupOutcome.WouldClean);

    public int Skipped => Info.Count(CleanupOutcome.Skipped);

    public int Failed => Info.Count(CleanupOutcome.Failed) + Info.Count(CleanupOutcome.PartiallyCleaned);

    public string CountsText =>
        $"{Format.Count(Cleaned)} {(Info.DryRun ? "temizlenecekti" : "temizlendi")} · {Format.Count(Skipped)} atlandı · {Format.Count(Failed)} hata";

    public string StatusText => !Info.IsComplete
        ? "Yarım kaldı"
        : Info.Cancelled
            ? "Durduruldu"
            : Failed > 0
                ? "Hatalarla tamamlandı"
                : "Tamamlandı";

    /// <summary>Read by screen readers for this list item.</summary>
    public override string ToString() => $"{DateText}, {ModeText}, {BytesText}, {StatusText}";

    public DialogTone Tone => !Info.IsComplete || Info.Cancelled || Failed > 0
        ? DialogTone.Warning
        : Info.DryRun ? DialogTone.Info : DialogTone.Success;
}

/// <summary>
/// Past cleanups from the audit logs in <c>history\cleanup-*.jsonl</c>, newest first, with every
/// item of the selected one: what was removed and why the rest was skipped.
/// </summary>
public sealed partial class HistoryViewModel : PageViewModel
{
    private readonly AppPaths _paths;
    private readonly IShellService _shell;
    private readonly TimeProvider _time;
    private List<HistorySessionViewModel> _all = [];
    private IReadOnlyList<CleanupResultRow> _details = [];

    public HistoryViewModel(AppPaths paths, IShellService shell, TimeProvider time)
    {
        _paths = paths;
        _shell = shell;
        _time = time;
    }

    public override string Title => "Geçmiş";

    public override string Description => "Önceki temizlikler: ne silindi, ne atlandı ve ne kadar yer açıldı.";

    public override string IconGlyph => "";

    public BulkObservableCollection<HistorySessionViewModel> Sessions { get; } = [];

    public bool HasSessions => Sessions.Count > 0;

    /// <summary>Logs that exist at all (also when the filter hides them).</summary>
    public bool HasAnyLog => _all.Count > 0;

    public string HistoryFolder => _paths.HistoryDirectory;

    [ObservableProperty]
    public partial bool ShowDryRuns { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(DetailTitle))]
    public partial HistorySessionViewModel? SelectedSession { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleDetails))]
    public partial ReportFilter DetailFilter { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<ReportTile> DetailTiles { get; private set; } = [];

    [ObservableProperty]
    public partial string? DetailError { get; private set; }

    public bool HasSelection => SelectedSession is not null;

    public string DetailTitle => SelectedSession is { } s ? $"{s.ModeText} · {s.DateText}" : string.Empty;

    public IReadOnlyList<CleanupResultRow> VisibleDetails => DetailFilter switch
    {
        ReportFilter.Cleaned => [.. _details.Where(r => !r.IsProblem)],
        ReportFilter.Problems => [.. _details.Where(r => r.IsProblem)],
        _ => _details,
    };

    public string AllTabText => $"Tümü ({Format.Count(_details.Count)})";

    public string CleanedTabText => $"Temizlenen ({Format.Count(_details.Count(r => !r.IsProblem))})";

    public string ProblemsTabText => $"Atlanan / hata ({Format.Count(_details.Count(r => r.IsProblem))})";

    public override void OnNavigatedTo() => Refresh();

    [RelayCommand]
    private void Refresh()
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var selected = SelectedSession?.FilePath;
        _all = [];
        foreach (var file in AuditLog.List(_paths.HistoryDirectory))
        {
            try
            {
                _all.Add(new HistorySessionViewModel(AuditLog.ReadSummary(file), now));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A log being written or locked by another program: shown on the next refresh.
            }
        }

        _all = [.. _all.OrderByDescending(s => s.Info.Time)];
        ApplyFilter();
        SelectedSession = Sessions.FirstOrDefault(s => s.FilePath == selected) ?? Sessions.FirstOrDefault();
        OnPropertyChanged(nameof(HasAnyLog));
    }

    partial void OnShowDryRunsChanged(bool value)
    {
        ApplyFilter();
        if (SelectedSession is not null && !Sessions.Contains(SelectedSession))
        {
            SelectedSession = Sessions.FirstOrDefault();
        }
    }

    private void ApplyFilter()
    {
        Sessions.ReplaceAll(_all.Where(s => ShowDryRuns || !s.IsDryRun));
        OnPropertyChanged(nameof(HasSessions));
    }

    partial void OnSelectedSessionChanged(HistorySessionViewModel? value)
    {
        DetailError = null;
        DetailFilter = ReportFilter.All;
        _details = [];
        DetailTiles = [];
        if (value is not null)
        {
            try
            {
                LoadDetails(value);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                DetailError = $"Kayıt okunamadı: {ex.Message}";
            }
        }

        OnPropertyChanged(nameof(VisibleDetails));
        OnPropertyChanged(nameof(AllTabText));
        OnPropertyChanged(nameof(CleanedTabText));
        OnPropertyChanged(nameof(ProblemsTabText));
    }

    private void LoadDetails(HistorySessionViewModel session)
    {
        var items = AuditLog.Read(session.FilePath).Where(r => r.Type == "item" && r.Path is not null).ToList();
        var preview = session.IsDryRun;
        _details = CleanupReportDialogViewModel.Order(items.Select(r => Row(r, preview)));

        long Bytes(params DeletionMethod[] methods) => items.Where(r => r.Method is { } m && methods.Contains(m)).Sum(r => r.Bytes ?? 0);
        var permanent = Bytes(DeletionMethod.Permanent, DeletionMethod.EmptyRecycleBin);
        var recycled = Bytes(DeletionMethod.RecycleBin);
        DetailTiles =
        [
            new(preview ? "Kalıcı silinecekti" : "Boşalan alan", Format.Bytes(permanent), preview ? "simülasyon" : "kalıcı silindi", DialogTone.Success),
            new(preview ? "Kutuya gidecekti" : "Kutuya taşınan", Format.Bytes(recycled), "geri alınabilir", DialogTone.Info),
            new("Atlanan", Format.Count(session.Skipped), "öğe", session.Skipped > 0 ? DialogTone.Warning : DialogTone.Info),
            new("Hata", Format.Count(session.Failed), "öğe", session.Failed > 0 ? DialogTone.Danger : DialogTone.Info),
        ];
    }

    private static CleanupResultRow Row(AuditRecord record, bool preview)
    {
        var outcome = record.Outcome ?? CleanupOutcome.Failed;
        var (text, tone) = CleanupReportDialogViewModel.Describe(outcome, record.Method ?? DeletionMethod.None, preview);
        var path = record.Path!;
        var name = record.Kind switch
        {
            CandidateKind.File => Path.GetFileName(path),
            CandidateKind.RecycleBin => $"Geri Dönüşüm Kutusu ({path.TrimEnd('\\')})",
            _ when record.Category is { } category => CategoryInfo.Of(category).Title,
            _ => Path.GetFileName(path.TrimEnd('\\')),
        };

        var reason = record.Reason;
        if (record.LiftedLocks is { Count: > 0 })
        {
            reason = string.IsNullOrEmpty(reason) ? "Kilidi bu temizlik için kaldırılmıştı." : $"{reason} (kilidi kaldırılmıştı)";
        }

        return new CleanupResultRow(
            string.IsNullOrEmpty(name) ? path : name,
            record.Kind == CandidateKind.File ? Path.GetDirectoryName(path) ?? path : path,
            text,
            tone,
            Format.Bytes(record.Bytes ?? 0),
            reason,
            outcome);
    }

    [RelayCommand]
    private void OpenHistoryFolder()
    {
        Directory.CreateDirectory(_paths.HistoryDirectory);
        _shell.OpenFolder(_paths.HistoryDirectory);
    }

    [RelayCommand]
    private void ShowLogFile(HistorySessionViewModel? session)
    {
        session ??= SelectedSession;
        if (session is not null)
        {
            _shell.ShowInExplorer(session.FilePath);
        }
    }
}
