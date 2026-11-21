using DiscCleaner.Core.Drives;
using DiscCleaner.Core.Exclusions;

namespace DiscCleaner.Core.Scanning;

/// <summary>Receives every file found during a scan.</summary>
public interface IScanObserver
{
    /// <summary>
    /// Called from several worker threads at once: implementations must be thread-safe and
    /// quick. An exception thrown here stops the scan and faults it.
    /// </summary>
    void OnFile(in ScannedFile file);
}

/// <summary>What to scan.</summary>
public sealed record ScanRequest
{
    /// <summary>Folders or volume roots (e.g. <c>C:\</c>, <c>D:\Games</c>). Nested roots are merged.</summary>
    public required IReadOnlyList<string> Roots { get; init; }

    /// <summary>
    /// The effective exclusion rules (built-ins with overrides plus user rules). Only
    /// "skip scanning" rules affect the scan; deletion locks are applied later.
    /// </summary>
    public IReadOnlyList<ExclusionRule> Exclusions { get; init; } = [];

    /// <summary>Folders read in parallel per volume; <c>null</c> picks a value for SSD/HDD.</summary>
    public int? MaxDegreeOfParallelismPerVolume { get; init; }
}

public enum ScanState
{
    Running,
    Pausing,
    Paused,
    Cancelling,
    Completed,
    Cancelled,
    Faulted,
}

public enum ScanErrorKind
{
    AccessDenied,
    PathTooLong,
    NotFound,
    IoError,
    Unsupported,
}

/// <summary>A location that could not be read. Scans continue past these.</summary>
public sealed record ScanError(string Path, ScanErrorKind Kind, string Message);

/// <summary>Live counters; cheap to poll from the UI.</summary>
public sealed record ScanProgress(
    ScanState State,
    long FilesScanned,
    long FoldersScanned,
    long BytesScanned,
    long ErrorCount,
    string? CurrentPath,
    long? EstimatedTotalBytes,
    TimeSpan Elapsed)
{
    /// <summary>
    /// 0..1 estimate when whole volumes are scanned (compared with their used space);
    /// <c>null</c> when no estimate exists.
    /// </summary>
    public double? Fraction => State == ScanState.Completed
        ? 1
        : EstimatedTotalBytes is > 0
            ? Math.Min(0.99, (double)BytesScanned / EstimatedTotalBytes.Value)
            : null;
}

/// <summary>One requested root: its tree, or why it could not be scanned.</summary>
public sealed record ScanRootResult
{
    /// <summary>The path as given in the request.</summary>
    public required string RequestedPath { get; init; }

    /// <summary>Canonical path that was scanned (junctions on the way resolved), when valid.</summary>
    public string? Path { get; init; }

    public FolderNode? Tree { get; init; }

    public DriveDescriptor? Drive { get; init; }

    public ScanError? Error { get; init; }

    /// <summary>Git working-tree root that contains <see cref="Path"/> from outside the tree, if any.</summary>
    public string? EnclosingGitRepository { get; init; }
}

/// <summary>Outcome of a scan (also of a cancelled one, with whatever was read so far).</summary>
public sealed record ScanResult
{
    public required IReadOnlyList<ScanRootResult> Roots { get; init; }

    public long FileCount { get; init; }

    public long FolderCount { get; init; }

    /// <summary>Size on disk of all scanned files.</summary>
    public long TotalBytes { get; init; }

    /// <summary>The first errors (capped); <see cref="ErrorCount"/> has the full number.</summary>
    public required IReadOnlyList<ScanError> Errors { get; init; }

    public long ErrorCount { get; init; }

    public bool WasCancelled { get; init; }

    /// <summary>Time spent scanning, pauses excluded.</summary>
    public TimeSpan Duration { get; init; }
}
