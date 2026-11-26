using System.Text.Json.Serialization;

namespace NsfCleaner.Core.Exclusions;

/// <summary>What an exclusion rule matches.</summary>
public enum ExclusionKind
{
    /// <summary>A folder and everything below it.</summary>
    Folder,

    /// <summary>One specific file.</summary>
    File,

    /// <summary>Every file whose name ends with the extension (e.g. <c>.psd</c>, <c>.tar.gz</c>).</summary>
    Extension,

    /// <summary>Source files inside any Git working tree (build output folders excepted). Built-in only.</summary>
    GitRepositories,
}

/// <summary>How strongly an exclusion applies.</summary>
public enum ExclusionMode
{
    /// <summary>Scanned and shown (sizes count), but can never be deleted.</summary>
    LockDeletion,

    /// <summary>Not scanned or listed at all — and therefore never deleted either.</summary>
    SkipScan,
}

/// <summary>One entry of the user-editable exclusion list.</summary>
public sealed record ExclusionRule
{
    /// <summary>Stable identifier. Built-in rules use the <c>builtin.</c> prefix; user rules a GUID.</summary>
    public string Id { get; init; } = string.Empty;

    public ExclusionKind Kind { get; init; }

    /// <summary>
    /// Folder/file path (environment variables such as <c>%USERPROFILE%</c> are allowed)
    /// or an extension such as <c>.psd</c>. Unused for <see cref="ExclusionKind.GitRepositories"/>.
    /// </summary>
    public string Value { get; init; } = string.Empty;

    public ExclusionMode Mode { get; init; } = ExclusionMode.LockDeletion;

    public bool IsEnabled { get; init; } = true;

    /// <summary>Optional display name or note.</summary>
    public string? Label { get; init; }

    /// <summary>True for rules shipped with the app (defined in code, not stored in settings).</summary>
    [JsonIgnore]
    public bool IsBuiltIn { get; init; }

    /// <summary>
    /// Built-in folder rules only: sub-paths that stay cleanable, as segment patterns relative
    /// to the folder where <c>*</c> matches exactly one segment (e.g. <c>*\Cache</c> for the
    /// cache of every browser profile). Everything else in the folder stays protected.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<string> AllowedSubpaths { get; init; } = [];
}

/// <summary>How a path was matched by an exclusion.</summary>
public enum ExclusionMatchType
{
    /// <summary>The path is the excluded folder or file itself.</summary>
    Exact,

    /// <summary>The path lies inside an excluded folder.</summary>
    Inside,

    /// <summary>The file has an excluded extension.</summary>
    Extension,

    /// <summary>The path is a source item of a Git working tree.</summary>
    GitRepository,

    /// <summary>The folder contains an excluded folder or file, so deleting it would delete that too.</summary>
    ContainsExcludedItem,
}

public sealed record ExclusionMatch(ExclusionRule Rule, ExclusionMatchType Type)
{
    public ExclusionMode Mode => Rule.Mode;

    /// <summary>
    /// The user may lift this lock for a single item: a deletion lock on the item itself. Not
    /// when the folder merely contains an excluded item (that exclusion is changed instead), and
    /// never for "skip scanning" rules.
    /// </summary>
    public bool CanBeLiftedForItem => Mode == ExclusionMode.LockDeletion && Type != ExclusionMatchType.ContainsExcludedItem;
}
