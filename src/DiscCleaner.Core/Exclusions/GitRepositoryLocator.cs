using System.Collections.Concurrent;
using System.Collections.Frozen;
using DiscCleaner.Core.Paths;

namespace DiscCleaner.Core.Exclusions;

/// <summary>Finds the Git working tree that contains a path.</summary>
public interface IGitRepositoryLocator
{
    /// <summary>The working-tree root containing <paramref name="path"/> (or equal to it), or <c>null</c>.</summary>
    string? FindRepositoryRoot(string path);
}

/// <summary>
/// Walks up from a path looking for a <c>.git</c> folder (or the <c>.git</c> file used by
/// worktrees and submodules). Results are cached per directory, so use one instance per
/// operation rather than one for the app's lifetime.
/// </summary>
/// <remarks>
/// Volume roots and the given <c>ignoredRoots</c> (typically the user profile) are never
/// treated as repositories: a "dotfiles" repository in the home folder would otherwise
/// lock the entire profile, caches included.
/// </remarks>
public sealed class GitRepositoryLocator : IGitRepositoryLocator
{
    private readonly ConcurrentDictionary<string, string?> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly FrozenSet<string> _ignoredRoots;

    public GitRepositoryLocator(IEnumerable<string?>? ignoredRoots = null)
    {
        _ignoredRoots = (ignoredRoots ?? [])
            .Select(p => p is not null && PathNormalizer.TryNormalize(p, out var n, out _) ? n : null)
            .OfType<string>()
            .ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    public string? FindRepositoryRoot(string path)
    {
        var visited = new List<string>();
        string? found = null;

        for (var directory = path; directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if (_cache.TryGetValue(directory, out var cached))
            {
                found = cached;
                break;
            }

            visited.Add(directory);
            if (!IsIgnored(directory) && HasGitMarker(directory))
            {
                found = directory;
                break;
            }
        }

        foreach (var directory in visited)
        {
            _cache[directory] = found;
        }

        return found;
    }

    private bool IsIgnored(string directory) =>
        _ignoredRoots.Contains(directory) || Path.GetPathRoot(directory)?.Length == directory.Length;

    private static bool HasGitMarker(string directory)
    {
        var marker = Path.Join(directory, ".git");
        return Directory.Exists(marker) || File.Exists(marker);
    }
}
