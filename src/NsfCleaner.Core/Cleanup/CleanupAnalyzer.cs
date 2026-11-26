using Microsoft.Extensions.Logging;
using NsfCleaner.Core.Config;
using NsfCleaner.Core.Paths;
using NsfCleaner.Core.Protection;

namespace NsfCleaner.Core.Cleanup;

/// <summary>
/// Turns scans into cleanup candidates with a risk level (1 safe, 2 rebuildable cache,
/// 3 review, 4 protected). Usage:
/// <code>
/// var analysis = analyzer.BeginAnalysis(settings);
/// var scan = engine.Start(request with { Exclusions = analysis.Exclusions }, analysis);
/// var report = await analysis.CompleteAsync(await scan.Completion);
/// </code>
/// </summary>
public sealed class CleanupAnalyzer(
    SystemPaths paths,
    ProtectionGuard guard,
    IInstalledSoftwareCatalog software,
    IRecycleBinInfo recycleBin,
    TimeProvider time,
    ILogger<CleanupAnalyzer> logger)
{
    public CleanupAnalysis BeginAnalysis(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new CleanupAnalysis(paths, guard, software, recycleBin, settings, time.GetUtcNow().UtcDateTime, logger);
    }
}
