using System.Collections.Frozen;
using NsfCleaner.Core.Paths;
using static NsfCleaner.Core.Paths.PathComparison;

namespace NsfCleaner.Core.Exclusions;

/// <summary>
/// Answers "is this path excluded, and how strongly?" for a compiled set of exclusion rules.
/// Input paths must be canonical (as produced by the scanner or by the protection guard).
/// </summary>
/// <remarks>
/// <para>When several rules match, <see cref="ExclusionMode.SkipScan"/> wins over <see cref="ExclusionMode.LockDeletion"/>.</para>
/// <para>
/// Extension rules apply to files that are candidates themselves. A folder candidate (for
/// example a project's <c>obj</c> folder) is not blocked because it contains <c>.cs</c> files;
/// it is blocked only by folder/file rules at or below it, or by the Git rule.
/// </para>
/// </remarks>
public sealed class ExclusionEvaluator
{
    /// <summary>Folder names inside a Git working tree that hold rebuildable output, not sources.</summary>
    public static readonly FrozenSet<string> GitBuildOutputFolderNames = new[]
    {
        "node_modules", "bin", "obj", "build", "dist", "target", ".gradle",
        "Library", "Temp", "Logs", "__pycache__",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private readonly CompiledPathRule[] _folders;
    private readonly CompiledPathRule[] _files;
    private readonly ExclusionRule[] _extensions;
    private readonly ExclusionRule? _gitRule;
    private readonly IGitRepositoryLocator? _gitLocator;

    public ExclusionEvaluator(IEnumerable<ExclusionRule> rules, IGitRepositoryLocator? gitLocator = null)
    {
        ArgumentNullException.ThrowIfNull(rules);

        var folders = new List<CompiledPathRule>();
        var files = new List<CompiledPathRule>();
        var extensions = new List<ExclusionRule>();
        var skipped = new List<ExclusionRule>();

        foreach (var rule in rules)
        {
            if (!rule.IsEnabled)
            {
                continue;
            }

            switch (rule.Kind)
            {
                case ExclusionKind.Folder:
                case ExclusionKind.File:
                    if (!ExclusionRuleValidator.TryResolvePath(rule.Value, out var path))
                    {
                        skipped.Add(rule);
                        break;
                    }

                    var allowed = rule.AllowedSubpaths
                        .Select(p => p.Split('\\', StringSplitOptions.RemoveEmptyEntries))
                        .Where(p => p.Length > 0)
                        .ToArray();
                    (rule.Kind == ExclusionKind.Folder ? folders : files).Add(new CompiledPathRule(rule, path, allowed));
                    break;

                case ExclusionKind.Extension:
                    if (ExclusionRuleValidator.TryNormalizeExtension(rule.Value, out var extension))
                    {
                        extensions.Add(rule with { Value = extension });
                    }
                    else
                    {
                        skipped.Add(rule);
                    }

                    break;

                case ExclusionKind.GitRepositories:
                    if (gitLocator is not null && (_gitRule is null || rule.Mode == ExclusionMode.SkipScan))
                    {
                        _gitRule = rule;
                    }

                    break;

                default:
                    skipped.Add(rule);
                    break;
            }
        }

        _folders = [.. folders];
        _files = [.. files];
        _extensions = [.. extensions];
        _gitLocator = _gitRule is null ? null : gitLocator;
        SkippedRules = skipped;
    }

    /// <summary>Enabled rules that could not be applied (unresolvable path, invalid extension...).</summary>
    public IReadOnlyList<ExclusionRule> SkippedRules { get; }

    /// <summary>The strongest exclusion matching the path itself, or <c>null</c>.</summary>
    public ExclusionMatch? Match(string path, bool isDirectory) => Match(path, isDirectory, ignoredRuleIds: null);

    /// <summary>
    /// The strongest exclusion matching the path itself, leaving out the rules in
    /// <paramref name="ignoredRuleIds"/> (locks the user lifted for this one item).
    /// </summary>
    public ExclusionMatch? Match(string path, bool isDirectory, IReadOnlyCollection<string>? ignoredRuleIds)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ExclusionMatch? best = null;

        foreach (var folder in _folders)
        {
            if (IsSameOrUnder(path, folder.Path) && !IsAllowedSubpath(path, folder) && !IsIgnored(folder.Rule, ignoredRuleIds))
            {
                Consider(ref best, folder.Rule, path.Length == folder.Path.Length ? ExclusionMatchType.Exact : ExclusionMatchType.Inside);
            }
        }

        foreach (var file in _files)
        {
            if (AreEqual(path, file.Path) && !IsIgnored(file.Rule, ignoredRuleIds))
            {
                Consider(ref best, file.Rule, ExclusionMatchType.Exact);
            }
        }

        if (!isDirectory)
        {
            var name = Path.GetFileName(path.AsSpan());
            foreach (var extension in _extensions)
            {
                if (name.Length > extension.Value.Length
                    && name.EndsWith(extension.Value, StringComparison.OrdinalIgnoreCase)
                    && !IsIgnored(extension, ignoredRuleIds))
                {
                    Consider(ref best, extension, ExclusionMatchType.Extension);
                }
            }
        }

        if (_gitRule is not null && _gitLocator is not null && best?.Mode != ExclusionMode.SkipScan && !IsIgnored(_gitRule, ignoredRuleIds))
        {
            var repositoryRoot = _gitLocator.FindRepositoryRoot(path);
            if (repositoryRoot is not null && !IsInsideBuildOutput(path, repositoryRoot))
            {
                Consider(ref best, _gitRule, ExclusionMatchType.GitRepository);
            }
        }

        return best;
    }

    /// <summary>Should the scanner leave this entry out (and, for a folder, not descend into it)?</summary>
    public bool ShouldSkipScanning(string path, bool isDirectory) =>
        Match(path, isDirectory)?.Mode == ExclusionMode.SkipScan;

    /// <summary>
    /// True when a "skip scanning" folder/file rule covers this folder and everything below
    /// it, so a scanner need not open it. A rule with carve-outs still lets the scanner
    /// descend towards them (files on the way are filtered with <see cref="ShouldSkipScanning"/>).
    /// The Git rule is not considered: scanners recognise repositories while traversing.
    /// </summary>
    public bool ShouldSkipScanningSubtree(string directoryPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(directoryPath);

        foreach (var folder in _folders)
        {
            if (folder.Rule.Mode == ExclusionMode.SkipScan
                && IsSameOrUnder(directoryPath, folder.Path)
                && !MayLeadToAllowedSubpath(directoryPath, folder))
            {
                return true;
            }
        }

        foreach (var file in _files)
        {
            if (file.Rule.Mode == ExclusionMode.SkipScan && AreEqual(directoryPath, file.Path))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The exclusion that forbids deleting this item, or <c>null</c>. For a folder this also
    /// covers excluded folders/files somewhere inside it.
    /// </summary>
    public ExclusionMatch? GetDeletionLock(string path, bool isDirectory) => GetDeletionLock(path, isDirectory, ignoredRuleIds: null);

    /// <summary>
    /// As <see cref="GetDeletionLock(string, bool)"/>, leaving out the rules in
    /// <paramref name="ignoredRuleIds"/> when they match the path itself. Excluded items
    /// inside a folder always lock it: lifting a lock never reaches other excluded items.
    /// </summary>
    public ExclusionMatch? GetDeletionLock(string path, bool isDirectory, IReadOnlyCollection<string>? ignoredRuleIds)
    {
        var match = Match(path, isDirectory, ignoredRuleIds);
        if (match is not null || !isDirectory)
        {
            return match;
        }

        foreach (var rule in _folders.Concat(_files))
        {
            if (IsStrictlyUnder(rule.Path, path))
            {
                return new ExclusionMatch(rule.Rule, ExclusionMatchType.ContainsExcludedItem);
            }
        }

        return null;
    }

    private static bool IsIgnored(ExclusionRule rule, IReadOnlyCollection<string>? ignoredRuleIds) =>
        ignoredRuleIds is { Count: > 0 } && rule.Mode == ExclusionMode.LockDeletion && ignoredRuleIds.Contains(rule.Id);

    private static void Consider(ref ExclusionMatch? best, ExclusionRule rule, ExclusionMatchType type)
    {
        if (best is null || (rule.Mode == ExclusionMode.SkipScan && best.Mode != ExclusionMode.SkipScan))
        {
            best = new ExclusionMatch(rule, type);
        }
    }

    private static bool IsAllowedSubpath(string path, CompiledPathRule rule)
    {
        if (rule.AllowedSubpaths.Length == 0 || path.Length == rule.Path.Length)
        {
            return false;
        }

        var relative = PathComparison.RelativeSegments(path, rule.Path);
        foreach (var pattern in rule.AllowedSubpaths)
        {
            if (pattern.Length > relative.Length)
            {
                continue;
            }

            var matches = true;
            for (var i = 0; i < pattern.Length && matches; i++)
            {
                matches = pattern[i] == "*" || string.Equals(pattern[i], relative[i], StringComparison.OrdinalIgnoreCase);
            }

            if (matches)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Is this folder inside a carve-out, or could one lie below it?</summary>
    private static bool MayLeadToAllowedSubpath(string directoryPath, CompiledPathRule rule)
    {
        if (rule.AllowedSubpaths.Length == 0)
        {
            return false;
        }

        var relative = PathComparison.RelativeSegments(directoryPath, rule.Path);
        foreach (var pattern in rule.AllowedSubpaths)
        {
            var count = Math.Min(pattern.Length, relative.Length);
            var matches = true;
            for (var i = 0; i < count && matches; i++)
            {
                matches = pattern[i] == "*" || string.Equals(pattern[i], relative[i], StringComparison.OrdinalIgnoreCase);
            }

            if (matches)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInsideBuildOutput(string path, string repositoryRoot)
    {
        var relative = PathComparison.RelativeSegments(path, repositoryRoot);
        if (relative.Length == 0 || relative[0].Equals(".git", StringComparison.OrdinalIgnoreCase))
        {
            return false; // the repository folder itself and its history are never build output
        }

        foreach (var segment in relative)
        {
            if (GitBuildOutputFolderNames.Contains(segment))
            {
                return true;
            }
        }

        return false;
    }

    private sealed record CompiledPathRule(ExclusionRule Rule, string Path, string[][] AllowedSubpaths);
}
