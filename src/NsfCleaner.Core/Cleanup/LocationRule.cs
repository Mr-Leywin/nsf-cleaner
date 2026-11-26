using System.IO.Enumeration;
using NsfCleaner.Core.Models;
using NsfCleaner.Core.Paths;

namespace NsfCleaner.Core.Cleanup;

/// <summary>
/// A known place whose contents are cleanable: a temp folder, a cache... Anchored rules start
/// at a known folder (<see cref="Root"/> + <see cref="Pattern"/>); unanchored ones are a folder
/// name sequence that can appear anywhere (<see cref="Anywhere"/>, e.g. <c>steamapps\shadercache</c>).
/// Pattern segments may use <c>*</c> and <c>?</c> within a name.
/// </summary>
internal sealed record LocationRule
{
    public required string Id { get; init; }

    public required CleanupCategory Category { get; init; }

    public required RiskLevel Level { get; init; }

    public required string Title { get; init; }

    public string? Root { get; init; }

    public string[] Pattern { get; init; } = [];

    public string[]? Anywhere { get; init; }

    /// <summary>A single file rather than a folder's contents (e.g. <c>Windows\MEMORY.DMP</c>).</summary>
    public string? File { get; init; }

    public ContentFilter? Filter { get; init; }

    /// <summary>
    /// Is <paramref name="folderPath"/> the candidate folder or inside it? On success
    /// <paramref name="candidateFolder"/> is the candidate folder, spelled as on disk.
    /// </summary>
    public bool TryMatch(string folderPath, out string candidateFolder)
    {
        candidateFolder = string.Empty;

        if (Anywhere is not null)
        {
            var segments = folderPath.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            for (var start = 1; start + Anywhere.Length <= segments.Length; start++)
            {
                if (SegmentsMatch(Anywhere, segments, start))
                {
                    candidateFolder = Prefix(folderPath, start + Anywhere.Length);
                    return true;
                }
            }

            return false;
        }

        if (Root is null || !PathComparison.IsSameOrUnder(folderPath, Root))
        {
            return false;
        }

        var relative = PathComparison.RelativeSegments(folderPath, Root);
        if (relative.Length < Pattern.Length || !SegmentsMatch(Pattern, relative, 0))
        {
            return false;
        }

        var rootSegments = Root.Split('\\', StringSplitOptions.RemoveEmptyEntries).Length;
        candidateFolder = Prefix(folderPath, rootSegments + Pattern.Length);
        return true;
    }

    private static bool SegmentsMatch(string[] pattern, string[] segments, int start)
    {
        for (var i = 0; i < pattern.Length; i++)
        {
            if (!FileSystemName.MatchesSimpleExpression(pattern[i], segments[start + i], ignoreCase: true))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The first <paramref name="count"/> segments of a canonical path (the drive counts as one).</summary>
    private static string Prefix(string path, int count)
    {
        var seen = 0;
        for (var i = 0; i < path.Length; i++)
        {
            if (path[i] == '\\' && ++seen == count)
            {
                return count == 1 ? path[..(i + 1)] : path[..i];
            }
        }

        return path;
    }
}
