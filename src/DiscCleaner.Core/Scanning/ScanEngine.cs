using DiscCleaner.Core.Drives;
using DiscCleaner.Core.Paths;
using Microsoft.Extensions.Logging;

namespace DiscCleaner.Core.Scanning;

/// <summary>Starts read-only scans of folders and volumes.</summary>
public sealed class ScanEngine(DriveDetector drives, SystemPaths systemPaths, ILogger<ScanEngine> logger)
{
    /// <summary>
    /// Starts scanning in the background and returns at once. Poll
    /// <see cref="ScanSession.GetProgress"/> for live counters and await
    /// <see cref="ScanSession.Completion"/> for the result.
    /// </summary>
    /// <param name="observer">Receives every file found (thread-safe); optional.</param>
    public ScanSession Start(ScanRequest request, IScanObserver? observer = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ScanSession.Start(request, observer, drives, systemPaths, logger, cancellationToken);
    }
}
