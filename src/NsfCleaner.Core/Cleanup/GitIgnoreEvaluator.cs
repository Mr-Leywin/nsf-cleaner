using System.Text;
using System.Text.RegularExpressions;
using NsfCleaner.Core.Paths;

namespace NsfCleaner.Core.Cleanup;

/// <summary>
/// Answers "does Git ignore this folder?" from the repository's <c>.gitignore</c> files and
/// <c>.git\info\exclude</c>. Covers the everyday syntax (<c>*</c>, <c>?</c>, <c>**</c>,
/// <c>[...]</c>, leading/trailing <c>/</c>, <c>!</c> negation), case-insensitively as Git
/// does on Windows. Used so that a build-output-like folder that is actually tracked
/// (a source folder named <c>build</c>) is never offered for cleanup.
/// </summary>
internal sealed class GitIgnoreEvaluator
{
    private readonly Dictionary<string, IgnorePattern[]> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();

    /// <summary>True when the folder, or a folder above it inside the repository, is ignored.</summary>
    public bool IsIgnoredDirectory(string repositoryRoot, string directory)
    {
        var relative = PathComparison.RelativeSegments(directory, repositoryRoot);
        if (relative.Length == 0)
        {
            return false;
        }

        for (var depth = 1; depth <= relative.Length; depth++)
        {
            if (Evaluate(repositoryRoot, relative, depth))
            {
                return true; // Git never looks inside an ignored folder
            }
        }

        return false;
    }

    /// <summary>Is the folder made of the first <paramref name="depth"/> segments ignored?</summary>
    private bool Evaluate(string repositoryRoot, string[] relative, int depth)
    {
        var ignored = false;

        // Lowest precedence first: info/exclude, then .gitignore files from the root down.
        foreach (var pattern in Patterns(Path.Join(repositoryRoot, @".git\info\exclude"), baseDepth: 0))
        {
            ApplyIfMatching(pattern, relative, depth, ref ignored);
        }

        var folder = repositoryRoot;
        for (var level = 0; level < depth; level++)
        {
            foreach (var pattern in Patterns(Path.Join(folder, ".gitignore"), level))
            {
                ApplyIfMatching(pattern, relative, depth, ref ignored);
            }

            folder = Path.Join(folder, relative[level]);
        }

        return ignored;
    }

    private static void ApplyIfMatching(IgnorePattern pattern, string[] relative, int depth, ref bool ignored)
    {
        // The pattern is relative to the folder of its .gitignore file.
        var subject = pattern.Anchored
            ? string.Join('/', relative, pattern.BaseDepth, depth - pattern.BaseDepth)
            : relative[depth - 1];

        if (pattern.Regex.IsMatch(subject))
        {
            ignored = !pattern.Negated;
        }
    }

    private IgnorePattern[] Patterns(string file, int baseDepth)
    {
        lock (_lock)
        {
            if (!_cache.TryGetValue(file, out var patterns))
            {
                patterns = Load(file, baseDepth);
                _cache[file] = patterns;
            }

            return patterns;
        }
    }

    private static IgnorePattern[] Load(string file, int baseDepth)
    {
        string[] lines;
        try
        {
            if (!File.Exists(file))
            {
                return [];
            }

            lines = File.ReadAllLines(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        return lines.Select(line => Parse(line, baseDepth)).OfType<IgnorePattern>().ToArray();
    }

    internal static IgnorePattern? Parse(string line, int baseDepth)
    {
        var text = line.TrimEnd();
        if (text.Length == 0 || text.StartsWith('#'))
        {
            return null;
        }

        var negated = text.StartsWith('!');
        if (negated)
        {
            text = text[1..];
        }

        text = text.TrimEnd('/'); // every subject here is a folder, so "dir/" and "dir" behave alike
        var anchored = text.Contains('/');
        text = text.TrimStart('/');
        if (text.Length == 0)
        {
            return null;
        }

        return new IgnorePattern(ToRegex(text), negated, anchored, baseDepth);
    }

    private static Regex ToRegex(string glob)
    {
        var regex = new StringBuilder("^");
        for (var i = 0; i < glob.Length; i++)
        {
            var c = glob[i];
            if (c == '*' && i + 1 < glob.Length && glob[i + 1] == '*')
            {
                var slashAfter = i + 2 < glob.Length && glob[i + 2] == '/';
                regex.Append(slashAfter ? "(?:.*/)?" : ".*");
                i += slashAfter ? 2 : 1;
            }
            else if (c == '*')
            {
                regex.Append("[^/]*");
            }
            else if (c == '?')
            {
                regex.Append("[^/]");
            }
            else if (c == '[' && glob.IndexOf(']', i + 1) is var end && end > i + 1)
            {
                var set = glob[(i + 1)..end];
                regex.Append('[').Append(set.StartsWith('!') ? "^" + Regex.Escape(set[1..]) : Regex.Escape(set)).Append(']');
                i = end;
            }
            else if (c == '\\' && i + 1 < glob.Length)
            {
                regex.Append(Regex.Escape(glob[++i].ToString()));
            }
            else
            {
                regex.Append(Regex.Escape(c.ToString()));
            }
        }

        return new Regex(regex.Append('$').ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    internal sealed record IgnorePattern(Regex Regex, bool Negated, bool Anchored, int BaseDepth);
}
