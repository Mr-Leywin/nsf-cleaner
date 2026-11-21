using DiscCleaner.Core.Exclusions;
using DiscCleaner.Core.Paths;

namespace DiscCleaner.Core.Scanning;

/// <summary>
/// The "skip scanning" part of the exclusion rules, shaped for a scanner. Deletion locks
/// do not affect scanning and are ignored here.
/// </summary>
/// <remarks>
/// Git repositories are recognised during traversal (a folder listing that contains
/// <c>.git</c>), not with extra file-system probes. With the Git rule set to "skip
/// scanning" the whole working tree is left out, build output included. Repositories at
/// the user profile or a volume root are ignored, as in <see cref="GitRepositoryLocator"/>.
/// </remarks>
internal sealed class ScanFilter
{
    private readonly ExclusionEvaluator? _evaluator;
    private readonly string? _userProfile;

    public ScanFilter(IEnumerable<ExclusionRule> rules, string? userProfile)
    {
        ArgumentNullException.ThrowIfNull(rules);

        var skipRules = rules.Where(r => r.IsEnabled && r.Mode == ExclusionMode.SkipScan).ToList();
        SkipsGitRepositories = skipRules.Any(r => r.Kind == ExclusionKind.GitRepositories);

        var pathRules = skipRules.Where(r => r.Kind != ExclusionKind.GitRepositories).ToList();
        if (pathRules.Count > 0)
        {
            _evaluator = new ExclusionEvaluator(pathRules);
        }

        // Folder rules without carve-outs are handled by not entering the folder at all.
        NeedsFileChecks = pathRules.Any(r =>
            r.Kind is ExclusionKind.File or ExclusionKind.Extension
            || (r.Kind == ExclusionKind.Folder && r.AllowedSubpaths.Count > 0));

        _userProfile = userProfile is not null && PathNormalizer.TryNormalize(userProfile, out var profile, out _) ? profile : null;
    }

    public bool SkipsGitRepositories { get; }

    /// <summary>Whether individual files must be checked (file/extension rules, folder carve-outs).</summary>
    public bool NeedsFileChecks { get; }

    public IReadOnlyList<ExclusionRule> SkippedRules => _evaluator?.SkippedRules ?? [];

    /// <summary>Do not open this folder at all.</summary>
    public bool ShouldSkipDirectory(string path) => _evaluator?.ShouldSkipScanningSubtree(path) == true;

    public bool ShouldSkipFile(string path) => _evaluator?.ShouldSkipScanning(path, isDirectory: false) == true;

    /// <summary>A <c>.git</c> here does not make the folder a repository (dotfiles in the profile, volume roots).</summary>
    public bool IsIgnoredGitRoot(string path) =>
        Path.GetPathRoot(path)?.Length == path.Length
        || (_userProfile is not null && PathComparison.AreEqual(path, _userProfile));

    public IGitRepositoryLocator CreateGitLocator() => new GitRepositoryLocator([_userProfile]);
}
