using static NsfCleaner.Core.Paths.PathComparison;

namespace NsfCleaner.Core.Cleanup;

/// <summary>A rule that picks, in every duplicate group at once, which copy stays.</summary>
public enum KeeperRule
{
    /// <summary>The copy created first (the analysis' own suggestion).</summary>
    Oldest,

    /// <summary>The copy created last.</summary>
    Newest,

    /// <summary>The copy nearest to its drive's root (fewest folders).</summary>
    ShortestPath,

    /// <summary>The copy deepest in the folder tree.</summary>
    DeepestPath,

    /// <summary>A copy inside the chosen drive or folder stays; the copies elsewhere go.</summary>
    KeepInLocation,

    /// <summary>The copies inside the chosen drive or folder go; one elsewhere stays.</summary>
    DeleteInLocation,
}

public enum KeeperDecisionKind
{
    Applied,

    /// <summary>A location rule, but no copy of the group is in that location: the group is left as it is.</summary>
    NoCopyInLocation,

    /// <summary>"Delete what is in…" while every copy is there: the last one must stay, so the group is left as it is.</summary>
    AllCopiesInLocation,
}

/// <summary>What a rule decided for one group.</summary>
/// <param name="Keeper">The copy that stays (never deleted, whatever else is selected).</param>
/// <param name="ToDelete">The copies to select for deletion; never contains the keeper.</param>
public sealed record KeeperDecision(KeeperDecisionKind Kind, DuplicateFile? Keeper, IReadOnlyList<DuplicateFile> ToDelete)
{
    public static KeeperDecision Skip(KeeperDecisionKind kind) => new(kind, null, []);
}

/// <summary>
/// Applies a <see cref="KeeperRule"/> to a duplicate group. One copy always stays: the result
/// names a keeper and never selects it, and a rule that would leave no copy leaves the group
/// untouched instead. Ties are broken the same way every time (shorter path, then by name), so
/// applying a rule twice changes nothing.
/// </summary>
public static class DuplicateKeeperRules
{
    /// <param name="members">The group's copies as listed (the current keeper and the others).</param>
    /// <param name="location">For the location rules: a drive or folder.</param>
    /// <param name="currentKeeper">Kept when it already satisfies a location rule, so nothing moves needlessly.</param>
    public static KeeperDecision Decide(IReadOnlyList<DuplicateFile> members, KeeperRule rule, string? location = null, string? currentKeeper = null)
    {
        ArgumentNullException.ThrowIfNull(members);
        if (members.Count < 2)
        {
            return KeeperDecision.Skip(KeeperDecisionKind.NoCopyInLocation);
        }

        switch (rule)
        {
            case KeeperRule.KeepInLocation or KeeperRule.DeleteInLocation:
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(location);
                var inside = members.Where(m => IsSameOrUnder(m.Path, location)).ToList();
                var outside = members.Where(m => !IsSameOrUnder(m.Path, location)).ToList();
                if (inside.Count == 0)
                {
                    return KeeperDecision.Skip(KeeperDecisionKind.NoCopyInLocation);
                }

                if (rule == KeeperRule.KeepInLocation)
                {
                    var keeper = Current(inside, currentKeeper) ?? Oldest(inside);
                    return new KeeperDecision(KeeperDecisionKind.Applied, keeper, outside);
                }

                if (outside.Count == 0)
                {
                    return KeeperDecision.Skip(KeeperDecisionKind.AllCopiesInLocation);
                }

                var survivor = Current(outside, currentKeeper) ?? Oldest(outside);
                return new KeeperDecision(KeeperDecisionKind.Applied, survivor, inside);
            }

            default:
            {
                var keeper = rule switch
                {
                    KeeperRule.Newest => members.OrderByDescending(m => m.CreationTimeUtc).ThenBy(m => m.Path.Length).ThenBy(m => m.Path, StringComparer.OrdinalIgnoreCase).First(),
                    KeeperRule.ShortestPath => members.OrderBy(Depth).ThenBy(m => m.Path.Length).ThenBy(m => m.Path, StringComparer.OrdinalIgnoreCase).First(),
                    KeeperRule.DeepestPath => members.OrderByDescending(Depth).ThenByDescending(m => m.Path.Length).ThenBy(m => m.Path, StringComparer.OrdinalIgnoreCase).First(),
                    _ => Oldest(members),
                };
                return new KeeperDecision(KeeperDecisionKind.Applied, keeper, [.. members.Where(m => !ReferenceEquals(m, keeper))]);
            }
        }
    }

    /// <summary>The analysis' suggestion: created first, then the shorter path.</summary>
    private static DuplicateFile Oldest(IEnumerable<DuplicateFile> files) =>
        files.OrderBy(m => m.CreationTimeUtc).ThenBy(m => m.Path.Length).ThenBy(m => m.Path, StringComparer.OrdinalIgnoreCase).First();

    private static DuplicateFile? Current(IEnumerable<DuplicateFile> files, string? currentKeeper) =>
        currentKeeper is null ? null : files.FirstOrDefault(f => AreEqual(f.Path, currentKeeper));

    private static int Depth(DuplicateFile file) => file.Path.Count(c => c == '\\');
}
