namespace DiscCleaner.Core.Paths;

/// <summary>
/// Case-insensitive comparisons between paths already canonicalized by
/// <see cref="PathNormalizer"/>. Containment is checked on whole segments, so
/// <c>C:\Data2</c> is never considered to be inside <c>C:\Data</c>.
/// </summary>
public static class PathComparison
{
    public static StringComparer Comparer => StringComparer.OrdinalIgnoreCase;

    public static bool AreEqual(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary><paramref name="path"/> equals <paramref name="root"/> or lies somewhere below it.</summary>
    public static bool IsSameOrUnder(string path, string root)
    {
        if (path.Length < root.Length || !path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return path.Length == root.Length
            || root.EndsWith('\\')
            || path[root.Length] == '\\';
    }

    /// <summary><paramref name="path"/> lies below <paramref name="root"/> (and is not equal to it).</summary>
    public static bool IsStrictlyUnder(string path, string root) =>
        path.Length > root.Length && IsSameOrUnder(path, root);

    /// <summary>
    /// Segments of <paramref name="path"/> below <paramref name="root"/>; empty when they are equal.
    /// The caller must already know that <paramref name="path"/> is the same as or under <paramref name="root"/>.
    /// </summary>
    public static string[] RelativeSegments(string path, string root)
    {
        if (path.Length <= root.Length)
        {
            return [];
        }

        var start = root.EndsWith('\\') ? root.Length : root.Length + 1;
        return path[start..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
    }
}
