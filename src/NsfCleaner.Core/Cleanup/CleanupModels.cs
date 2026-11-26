using NsfCleaner.Core.Exclusions;
using NsfCleaner.Core.Models;
using NsfCleaner.Core.Protection;

namespace NsfCleaner.Core.Cleanup;

/// <summary>What a cleanup candidate is, for grouping and wording in the UI.</summary>
public enum CleanupCategory
{
    // Level 1
    TempFiles,
    WindowsUpdate,
    DeliveryOptimization,
    Prefetch,
    ThumbnailCache,
    CrashDumps,
    OldLogs,
    RecycleBin,
    EmptyFolders,
    BrokenShortcuts,

    // Level 2
    BrowserCache,
    GpuShaderCache,
    AppCache,
    PackageCache,
    IdeCache,
    DevBuildOutput,

    // Level 3
    LargeFiles,
    OldDownloads,
    Duplicates,
    StaleFiles,
    OrphanedAppData,
}

/// <summary>What deleting the candidate means.</summary>
public enum CandidateKind
{
    /// <summary>The file at <see cref="CleanupCandidate.Path"/>.</summary>
    File,

    /// <summary>The folder at <see cref="CleanupCandidate.Path"/> with everything in it.</summary>
    Folder,

    /// <summary>
    /// The items inside the folder (matching <see cref="CleanupCandidate.Filter"/>, at any depth);
    /// the folder itself stays.
    /// </summary>
    FolderContents,

    /// <summary>The Recycle Bin of the volume at <see cref="CleanupCandidate.Path"/>, emptied through the shell.</summary>
    RecycleBin,
}

/// <summary>Which files of a <see cref="CandidateKind.FolderContents"/> candidate are meant.</summary>
public sealed record ContentFilter
{
    /// <summary>Only files whose last write is at least this old.</summary>
    public TimeSpan? MinAge { get; init; }

    /// <summary>Only files with one of these extensions (lower case, with the dot); empty = any.</summary>
    public IReadOnlyList<string> Extensions { get; init; } = [];

    /// <summary>Only files whose name matches one of these patterns (<c>*</c> and <c>?</c>); empty = any.</summary>
    public IReadOnlyList<string> NamePatterns { get; init; } = [];

    /// <summary>Include files in subfolders too.</summary>
    public bool Recursive { get; init; } = true;

    public bool Matches(string fileName, DateTime lastWriteTimeUtc, DateTime nowUtc)
    {
        if (MinAge is { } minAge && nowUtc - lastWriteTimeUtc < minAge)
        {
            return false;
        }

        if (Extensions.Count > 0 && !Extensions.Any(e => fileName.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return NamePatterns.Count == 0
            || NamePatterns.Any(p => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(p, fileName, ignoreCase: true));
    }
}

/// <summary>Something the user could delete, with how safe that is.</summary>
public sealed record CleanupCandidate
{
    /// <summary>Canonical path: a file, a folder, or a volume root for the Recycle Bin.</summary>
    public required string Path { get; init; }

    public required CandidateKind Kind { get; init; }

    public required CleanupCategory Category { get; init; }

    public required RiskLevel Level { get; init; }

    /// <summary>Identifies the rule that produced the candidate (e.g. <c>browser.chrome.cache</c>).</summary>
    public required string RuleId { get; init; }

    /// <summary>Short Turkish description for the results table.</summary>
    public required string Title { get; init; }

    /// <summary>Bytes freed on this disk (after the Recycle Bin is emptied, if that is used).</summary>
    public long Size { get; init; }

    public long FileCount { get; init; }

    /// <summary>Last change of the item (latest file write for folders).</summary>
    public DateTime? LastWriteTimeUtc { get; init; }

    public DateTime? LastAccessTimeUtc { get; init; }

    /// <summary>For <see cref="CandidateKind.FolderContents"/>: which files are meant (<c>null</c> = all).</summary>
    public ContentFilter? Filter { get; init; }

    /// <summary>Set on Level 4 entries listed for information only (e.g. <c>hiberfil.sys</c>).</summary>
    public ProtectionReason Protection { get; init; }

    /// <summary>An exclusion that locks the item; the user can lift it.</summary>
    public ExclusionMatch? Lock { get; init; }

    /// <summary>For duplicates: the <see cref="DuplicateGroup.Id"/> the file belongs to.</summary>
    public string? DuplicateGroupId { get; init; }

    public bool IsProtected => Protection != ProtectionReason.None;

    public bool IsLocked => Lock is not null;

    /// <summary>Can be put on a deletion list right now.</summary>
    public bool IsSelectable => !IsProtected && !IsLocked;

    /// <summary>
    /// <c>false</c> for safe items that still deserve a look before going (empty folders: they
    /// free no space and may be deliberate placeholders).
    /// </summary>
    public bool SuggestByDefault { get; init; } = true;

    /// <summary>Selected by default: safe items and rebuildable caches only, never Level 3.</summary>
    public bool IsPreselected => IsSelectable && SuggestByDefault && Level <= RiskLevel.Regenerable;
}

/// <summary>Files with identical content (same size and SHA-256).</summary>
public sealed record DuplicateGroup
{
    public required string Id { get; init; }

    /// <summary>SHA-256 of the content, hex.</summary>
    public required string Hash { get; init; }

    /// <summary>Size of one copy.</summary>
    public required long Size { get; init; }

    /// <summary>All copies; exactly one is the suggested keeper.</summary>
    public required IReadOnlyList<DuplicateFile> Files { get; init; }

    /// <summary>Space freed by keeping only one copy.</summary>
    public long WastedBytes => Size * (Files.Count - 1);
}

/// <param name="IsSuggestedKeeper">The oldest copy; the others are offered for deletion.</param>
public sealed record DuplicateFile(string Path, DateTime CreationTimeUtc, DateTime LastWriteTimeUtc, bool IsSuggestedKeeper);

public enum AnalysisStage
{
    Classifying,
    CheckingShortcuts,
    HashingDuplicates,
    Finished,
}

/// <param name="Done">Work done in the stage (bytes when hashing, items otherwise).</param>
/// <param name="Total">Work in the stage, same unit.</param>
public sealed record AnalysisProgress(AnalysisStage Stage, long Done, long Total);

/// <summary>Everything found after a scan, ready for the results view.</summary>
public sealed record CleanupReport
{
    /// <summary>Non-overlapping candidates: no candidate lies inside another one.</summary>
    public required IReadOnlyList<CleanupCandidate> Candidates { get; init; }

    public required IReadOnlyList<DuplicateGroup> DuplicateGroups { get; init; }

    /// <summary>Files that could not be read while looking for duplicates.</summary>
    public int UnreadableFiles { get; init; }

    public bool WasCancelled { get; init; }

    public TimeSpan Duration { get; init; }

    /// <summary>Total size of the selectable candidates at a level.</summary>
    public long SelectableSize(RiskLevel level) =>
        Candidates.Where(c => c.Level == level && c.IsSelectable).Sum(c => c.Size);
}
