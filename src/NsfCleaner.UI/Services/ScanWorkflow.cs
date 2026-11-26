using CommunityToolkit.Mvvm.ComponentModel;
using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Scanning;
using NsfCleaner.UI.Helpers;
using Microsoft.Extensions.Logging;

namespace NsfCleaner.UI.Services;

public enum WorkflowState
{
    Idle,
    Scanning,
    Paused,
    Analyzing,
    Finished,
    Cancelled,
    Failed,
}

/// <summary>A finished scan and its analysis.</summary>
/// <param name="Roots">What was scanned, as requested.</param>
/// <param name="WholeDrives">Whole volumes (not single folders) were scanned.</param>
public sealed record ScanOutcome(
    IReadOnlyList<string> Roots,
    bool WholeDrives,
    ScanResult Scan,
    CleanupReport Report,
    DateTime FinishedUtc);

/// <summary>
/// Runs a scan and its analysis, and exposes their progress for the UI. One run at a time;
/// the latest finished outcome stays available in <see cref="LastOutcome"/>.
/// </summary>
public sealed partial class ScanWorkflow(
    ScanEngine engine,
    CleanupAnalyzer analyzer,
    SettingsService settings,
    TimeProvider time,
    ILogger<ScanWorkflow> logger) : ObservableObject
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(150);

    private ScanSession? _session;
    private CancellationTokenSource? _cancel;

    /// <summary>Raised on the caller's context when a run finishes with results.</summary>
    public event EventHandler<ScanOutcome>? Completed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(IsPaused), nameof(StageText), nameof(CanPause), nameof(CanResume))]
    public partial WorkflowState State { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountersText), nameof(CurrentPath), nameof(ElapsedText), nameof(Fraction), nameof(IsIndeterminate), nameof(Percent))]
    public partial ScanProgress? ScanProgress { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StageText), nameof(Fraction), nameof(IsIndeterminate), nameof(Percent))]
    public partial AnalysisProgress? AnalysisProgress { get; private set; }

    [ObservableProperty]
    public partial ScanOutcome? LastOutcome { get; private set; }

    /// <summary>Why the last run did not finish, in Turkish.</summary>
    [ObservableProperty]
    public partial string? LastError { get; private set; }

    public bool IsRunning => State is WorkflowState.Scanning or WorkflowState.Paused or WorkflowState.Analyzing;

    public bool IsPaused => State == WorkflowState.Paused;

    public bool CanPause => State == WorkflowState.Scanning;

    public bool CanResume => State == WorkflowState.Paused;

    public string StageText => State switch
    {
        WorkflowState.Scanning => "Taranıyor…",
        WorkflowState.Paused => "Duraklatıldı",
        WorkflowState.Analyzing => AnalysisProgress?.Stage switch
        {
            AnalysisStage.CheckingShortcuts => "Sonuçlar hazırlanıyor: kısayollar denetleniyor",
            AnalysisStage.HashingDuplicates => "Sonuçlar hazırlanıyor: kopya dosyalar karşılaştırılıyor",
            _ => "Sonuçlar hazırlanıyor: dosyalar sınıflandırılıyor",
        },
        WorkflowState.Finished => "Tamamlandı",
        WorkflowState.Cancelled => "İptal edildi",
        WorkflowState.Failed => "Tarama tamamlanamadı",
        _ => string.Empty,
    };

    public string CountersText => ScanProgress is { } p
        ? $"{Format.Count(p.FilesScanned, "dosya")} · {Format.Count(p.FoldersScanned, "klasör")} · {Format.Bytes(p.BytesScanned)}"
        : string.Empty;

    public string? CurrentPath => State == WorkflowState.Analyzing ? null : ScanProgress?.CurrentPath;

    public string ElapsedText => ScanProgress is { } p ? Format.Duration(p.Elapsed) : string.Empty;

    /// <summary>0..1 while it can be estimated; <c>null</c> otherwise.</summary>
    public double? Fraction => State switch
    {
        WorkflowState.Analyzing when AnalysisProgress is { Stage: AnalysisStage.HashingDuplicates, Total: > 0 } a => (double)a.Done / a.Total,
        WorkflowState.Analyzing => null,
        _ => ScanProgress?.Fraction,
    };

    public bool IsIndeterminate => Fraction is null;

    public double Percent => (Fraction ?? 0) * 100;

    /// <summary>
    /// Scans <paramref name="roots"/> and analyses what was found. Returns <c>null</c> when the
    /// run was cancelled or failed (the previous outcome stays).
    /// </summary>
    public async Task<ScanOutcome?> RunAsync(IReadOnlyList<string> roots, bool wholeDrives)
    {
        ArgumentNullException.ThrowIfNull(roots);
        if (IsRunning || roots.Count == 0)
        {
            return null;
        }

        using var cancel = new CancellationTokenSource();
        _cancel = cancel;
        LastError = null;
        ScanProgress = null;
        AnalysisProgress = null;
        State = WorkflowState.Scanning;

        try
        {
            var analysis = analyzer.BeginAnalysis(settings.Current, offerRecycleBins: wholeDrives);
            ScanResult scan;
            using (var session = engine.Start(new ScanRequest { Roots = roots, Exclusions = analysis.Exclusions }, analysis, cancel.Token))
            {
                _session = session;
                while (!session.Completion.IsCompleted)
                {
                    Poll(session);
                    await Task.WhenAny(session.Completion, Task.Delay(PollInterval, CancellationToken.None));
                }

                Poll(session);
                scan = await session.Completion;
                _session = null;
            }

            if (scan.WasCancelled || cancel.IsCancellationRequested)
            {
                State = WorkflowState.Cancelled;
                return null;
            }

            State = WorkflowState.Analyzing;
            var progress = new Progress<AnalysisProgress>(p => AnalysisProgress = p);
            var report = await analysis.CompleteAsync(scan, progress, cancel.Token);
            if (report.WasCancelled || cancel.IsCancellationRequested)
            {
                State = WorkflowState.Cancelled;
                return null;
            }

            var outcome = new ScanOutcome(roots, wholeDrives, scan, report, time.GetUtcNow().UtcDateTime);
            LastOutcome = outcome;
            State = WorkflowState.Finished;
            logger.LogInformation(
                "Scan of {Roots} finished: {Files} files, {Candidates} candidates",
                string.Join(", ", roots),
                scan.FileCount,
                report.Candidates.Count);
            Completed?.Invoke(this, outcome);
            return outcome;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            State = WorkflowState.Cancelled;
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "Scan failed");
            LastError = ex.Message;
            State = WorkflowState.Failed;
            return null;
        }
        finally
        {
            _session = null;
            _cancel = null;
        }
    }

    public void Pause()
    {
        if (State == WorkflowState.Scanning && _session is { } session)
        {
            session.Pause();
            State = WorkflowState.Paused;
        }
    }

    public void Resume()
    {
        if (State == WorkflowState.Paused && _session is { } session)
        {
            session.Resume();
            State = WorkflowState.Scanning;
        }
    }

    public void Cancel()
    {
        if (IsRunning)
        {
            _session?.Cancel();
            _cancel?.Cancel();
        }
    }

    private void Poll(ScanSession session) => ScanProgress = session.GetProgress();
}
