using System.Diagnostics;
using System.Text;
using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Config;
using NsfCleaner.Core.Drives;
using NsfCleaner.Core.Models;
using NsfCleaner.Core.Paths;
using NsfCleaner.Core.Protection;
using NsfCleaner.Core.Scanning;
using Microsoft.Extensions.Logging.Abstractions;

namespace NsfCleaner.Tests.Cleanup;

/// <summary>
/// Opt-in, read-only analysis report of the real machine (nothing is deleted or modified).
/// Set NSFCLEANER_REPORT_OUTPUT to a file path (and optionally NSFCLEANER_REPORT_ROOTS,
/// ';'-separated; default: every local drive), then run:
/// dotnet test --project tests/NsfCleaner.Tests --filter-method "*Real_disk_report*" --explicit only
/// The report lists your own file paths: keep it local.
/// </summary>
public class RealDiskReportTests
{
    [Fact(Explicit = true)]
    public async Task Real_disk_report()
    {
        var output = Environment.GetEnvironmentVariable("NSFCLEANER_REPORT_OUTPUT");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(output), "NSFCLEANER_REPORT_OUTPUT is not set.");
        var ct = TestContext.Current.CancellationToken;

        var drives = new DriveDetector();
        var roots = Environment.GetEnvironmentVariable("NSFCLEANER_REPORT_ROOTS")?.Split(';', StringSplitOptions.RemoveEmptyEntries)
            ?? drives.GetDrives().Select(d => d.Root).ToArray();
        var paths = SystemPaths.Detect(AppPaths.CreateDefault());
        var analyzer = new CleanupAnalyzer(paths, new ProtectionGuard(paths), new InstalledSoftwareCatalog(paths), new ShellRecycleBinInfo(), TimeProvider.System, NullLogger<CleanupAnalyzer>.Instance);
        var analysis = analyzer.BeginAnalysis(AppSettings.Default);

        var heapBefore = GC.GetTotalMemory(forceFullCollection: true);
        var clock = Stopwatch.StartNew();
        using var session = new ScanEngine(drives, paths, NullLogger<ScanEngine>.Instance)
            .Start(new ScanRequest { Roots = roots, Exclusions = analysis.Exclusions }, analysis, ct);
        var scan = await session.Completion.WaitAsync(TimeSpan.FromHours(1), ct);
        var scanTime = clock.Elapsed;
        var heapAfterScan = GC.GetTotalMemory(forceFullCollection: true) - heapBefore;

        long hashed = 0, toHash = 0;
        var progress = new SynchronousProgress(p =>
        {
            if (p.Stage == AnalysisStage.HashingDuplicates)
            {
                hashed = p.Done;
                toHash = p.Total;
            }
        });
        clock.Restart();
        var report = await analysis.CompleteAsync(scan, progress, ct);
        var analysisTime = clock.Elapsed;
        var heapAfterAnalysis = GC.GetTotalMemory(forceFullCollection: true) - heapBefore;
        GC.KeepAlive(scan);

        var text = new StringBuilder();
        text.AppendLine($"NSF Cleaner read-only report, {DateTime.Now:yyyy-MM-dd HH:mm}, roots: {string.Join(", ", roots)}");
        text.AppendLine($"Scan: {scan.FileCount:N0} files, {scan.FolderCount:N0} folders, {GB(scan.TotalBytes)}, {scan.ErrorCount:N0} errors, {scanTime.TotalSeconds:N1} s");
        text.AppendLine($"Analysis completion: {analysisTime.TotalSeconds:N1} s; duplicate hashing read {GB(hashed)} of {GB(toHash)}; unreadable {report.UnreadableFiles:N0}");
        text.AppendLine($"Managed heap: after scan {heapAfterScan / 1e6:N0} MB, after analysis {heapAfterAnalysis / 1e6:N0} MB; peak working set {Process.GetCurrentProcess().PeakWorkingSet64 / 1e6:N0} MB");
        text.AppendLine();

        foreach (var level in Enum.GetValues<RiskLevel>())
        {
            var atLevel = report.Candidates.Where(c => c.Level == level).ToList();
            text.AppendLine($"== Level {(int)level} ({level}): {atLevel.Count:N0} items, {GB(atLevel.Sum(c => c.Size))}, selectable {GB(atLevel.Where(c => c.IsSelectable).Sum(c => c.Size))}");
            foreach (var category in atLevel.GroupBy(c => c.Category).OrderByDescending(g => g.Sum(c => c.Size)))
            {
                text.AppendLine($"  {category.Key}: {category.Count():N0} items, {GB(category.Sum(c => c.Size))} (locked {category.Count(c => c.IsLocked):N0})");
                var limit = category.Key is CleanupCategory.OrphanedAppData or CleanupCategory.BrokenShortcuts or CleanupCategory.DevBuildOutput ? 200 : 15;
                foreach (var candidate in category.OrderByDescending(c => c.Size).Take(limit))
                {
                    var flags = candidate.IsProtected ? $" [protected: {candidate.Protection}]" : candidate.IsLocked ? $" [locked: {candidate.Lock!.Rule.Id}]" : string.Empty;
                    text.AppendLine($"    {MB(candidate.Size),10}  {candidate.Kind,-14} {candidate.Path}  — {candidate.Title}{flags}");
                }
            }
        }

        text.AppendLine();
        text.AppendLine($"== Duplicate groups: {report.DuplicateGroups.Count:N0}, wasted {GB(report.DuplicateGroups.Sum(g => g.WastedBytes))}");
        foreach (var group in report.DuplicateGroups.OrderByDescending(g => g.WastedBytes).Take(15))
        {
            text.AppendLine($"  {MB(group.Size)} x{group.Files.Count}: {string.Join(" | ", group.Files.Select(f => (f.IsSuggestedKeeper ? "*" : "") + f.Path))}");
        }

        await File.WriteAllTextAsync(output!, text.ToString(), ct);
    }

    private static string GB(long bytes) => $"{bytes / 1e9:N2} GB";

    private static string MB(long bytes) => $"{bytes / 1e6:N1} MB";

    private sealed class SynchronousProgress(Action<AnalysisProgress> handler) : IProgress<AnalysisProgress>
    {
        public void Report(AnalysisProgress value) => handler(value);
    }
}
