using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Config;

namespace NsfCleaner.Core.Deletion;

/// <summary>What to clean and how.</summary>
public sealed record CleanupRequest
{
    /// <summary>The candidates the user selected (from a <see cref="CleanupReport"/>).</summary>
    public required IReadOnlyList<CleanupCandidate> Items { get; init; }

    /// <summary>Duplicate groups of the same report: one copy of every group is always kept.</summary>
    public IReadOnlyList<DuplicateGroup> DuplicateGroups { get; init; } = [];

    public DeleteMode Mode { get; init; } = DeleteMode.RecycleBin;

    /// <summary>Delete Level 1–2 items permanently even in Recycle Bin mode (frees the space at once).</summary>
    public bool DeleteCachesPermanently { get; init; }

    /// <summary>Check and count everything, delete nothing.</summary>
    public bool DryRun { get; init; }

    /// <summary>
    /// Deletion locks the user lifted for single items (see <see cref="LockOverride"/>). Each
    /// applies only to its exact path and rule; protection (Level 4) is never affected.
    /// </summary>
    public IReadOnlyList<LockOverride> UnlockedItems { get; init; } = [];
}

public enum CleanupOutcome
{
    /// <summary>Moved to the Recycle Bin.</summary>
    Recycled,

    /// <summary>Deleted permanently (or the Recycle Bin was emptied).</summary>
    Deleted,

    /// <summary>Part of it was cleaned; see the failures.</summary>
    PartiallyCleaned,

    /// <summary>Dry run: would have been cleaned.</summary>
    WouldClean,

    /// <summary>Not touched, on purpose (protected, locked, changed, last copy...).</summary>
    Skipped,

    /// <summary>Could not be cleaned (in use, access denied...).</summary>
    Failed,
}

public enum DeletionMethod
{
    None,
    RecycleBin,
    Permanent,
    EmptyRecycleBin,
}

/// <summary>A file or folder that could not be removed, and why.</summary>
public sealed record CleanupFailure(string Path, string Reason);

public sealed record CleanupItemResult
{
    public required CleanupCandidate Candidate { get; init; }

    public required CleanupOutcome Outcome { get; init; }

    public DeletionMethod Method { get; init; }

    /// <summary>Bytes removed (moved to the Recycle Bin or freed).</summary>
    public long Bytes { get; init; }

    public long Files { get; init; }

    /// <summary>Why it was skipped or failed, in Turkish.</summary>
    public string? Reason { get; init; }

    public IReadOnlyList<CleanupFailure> Failures { get; init; } = [];

    /// <summary>
    /// The user stopped the cleanup while this item was being worked on. What was removed until
    /// then is counted in <see cref="Bytes"/> and <see cref="Files"/>; the rest is where it was.
    /// </summary>
    public bool Interrupted { get; init; }
}

public sealed record CleanupResult
{
    public required IReadOnlyList<CleanupItemResult> Items { get; init; }

    public bool DryRun { get; init; }

    public bool Cancelled { get; init; }

    public TimeSpan Duration { get; init; }

    /// <summary>The audit log of this run.</summary>
    public string? AuditLogPath { get; init; }

    public long Bytes => Items.Sum(i => i.Bytes);
}

/// <summary>
/// Where a cleanup is. Reported when an item starts and, while a large item (a folder, a Recycle
/// Bin) is worked on, a few times a second with what was removed inside it so far.
/// </summary>
/// <param name="ItemsDone">Items finished.</param>
/// <param name="ItemsTotal">Items in the run.</param>
/// <param name="Bytes">Bytes removed by the finished items.</param>
/// <param name="CurrentItem">Path of the item being worked on; <c>null</c> once all are done.</param>
public sealed record CleanupProgress(int ItemsDone, int ItemsTotal, long Bytes, string? CurrentItem)
{
    /// <summary>The item being worked on.</summary>
    public CleanupCandidate? Item { get; init; }

    /// <summary>How the item is removed (<see cref="DeletionMethod.None"/> in a dry run).</summary>
    public DeletionMethod Method { get; init; }

    /// <summary>Files removed inside the current item so far.</summary>
    public long ItemFiles { get; init; }

    /// <summary>Bytes removed inside the current item so far.</summary>
    public long ItemBytes { get; init; }

    /// <summary>What the current item is expected to free, when known.</summary>
    public long? ItemTotalBytes { get; init; }

    /// <summary>The run as a whole, counting the part of the current item already done (0..1).</summary>
    public double Fraction
    {
        get
        {
            if (ItemsTotal <= 0)
            {
                return 0;
            }

            var inItem = ItemTotalBytes is > 0 && CurrentItem is not null
                ? Math.Clamp((double)ItemBytes / ItemTotalBytes.Value, 0, 0.99)
                : 0;
            return Math.Clamp((ItemsDone + inItem) / ItemsTotal, 0, 1);
        }
    }
}
