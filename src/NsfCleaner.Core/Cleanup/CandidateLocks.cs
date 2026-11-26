using NsfCleaner.Core.Config;
using NsfCleaner.Core.Exclusions;
using NsfCleaner.Core.Paths;
using static NsfCleaner.Core.Paths.PathComparison;

namespace NsfCleaner.Core.Cleanup;

/// <summary>
/// A deletion lock the user lifted for one item, for one cleanup. Not saved anywhere: a new
/// scan shows the item locked again. Level 4 protection can never be lifted.
/// </summary>
/// <param name="Path">The candidate's path, exactly as in the report.</param>
/// <param name="RuleId">The exclusion rule whose lock is lifted for that path only.</param>
public sealed record LockOverride(string Path, string RuleId);

/// <summary>
/// Which exclusion locks a candidate. The analysis, the cleanup and the results view use this
/// one definition, so what the user sees as locked is exactly what the cleanup refuses.
/// </summary>
public sealed class CandidateLocks
{
    private readonly ExclusionEvaluator _evaluator;
    private readonly ILookup<string, string> _overrides;

    public CandidateLocks(IEnumerable<ExclusionRule> rules, SystemPaths paths, IEnumerable<LockOverride>? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(paths);
        _evaluator = new ExclusionEvaluator(rules, new GitRepositoryLocator([paths.UserProfile]));
        _overrides = (overrides ?? []).ToLookup(o => o.Path, o => o.RuleId, Comparer);
    }

    /// <summary>Locks from the current settings (built-in rules with overrides, then user rules).</summary>
    public static CandidateLocks FromSettings(AppSettings settings, SystemPaths paths, IEnumerable<LockOverride>? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new CandidateLocks(settings.Exclusions.ComposeWith(BuiltInExclusions.Create(paths)), paths, overrides);
    }

    /// <summary>The lock on the candidate, or <c>null</c> when it may be deleted as far as exclusions go.</summary>
    public ExclusionMatch? Find(CleanupCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        return Find(candidate.Path, candidate.Kind);
    }

    /// <inheritdoc cref="Find(CleanupCandidate)" />
    public ExclusionMatch? Find(string path, CandidateKind kind) => kind switch
    {
        CandidateKind.RecycleBin => null,

        // Only the folder itself counts: excluded items inside are skipped one by one when cleaning.
        CandidateKind.FolderContents => _evaluator.Match(path, isDirectory: true),

        _ => _evaluator.GetDeletionLock(path, kind == CandidateKind.Folder, LiftedFor(path)),
    };

    /// <summary>Rules whose lock the user lifted for exactly this path.</summary>
    public IReadOnlyCollection<string> LiftedFor(string path) => _overrides.Contains(path) ? [.. _overrides[path]] : [];

    /// <summary>True when an override is what keeps the item unlocked (it would be locked without it).</summary>
    public bool IsLifted(string path, CandidateKind kind) =>
        kind is CandidateKind.File or CandidateKind.Folder
        && _overrides.Contains(path)
        && _evaluator.GetDeletionLock(path, kind == CandidateKind.Folder) is not null;
}
