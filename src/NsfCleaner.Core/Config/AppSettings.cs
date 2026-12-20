using NsfCleaner.Core.Exclusions;

namespace NsfCleaner.Core.Config;

/// <summary>
/// Everything the user can configure. Immutable: change it with <c>with</c> expressions
/// and save the new instance through <see cref="SettingsStore"/>.
/// </summary>
public sealed record AppSettings
{
    public const int CurrentSchemaVersion = 1;

    public static AppSettings Default { get; } = new();

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public ScanSettings Scan { get; init; } = new();

    public CleanupSettings Cleanup { get; init; } = new();

    public ExclusionSettings Exclusions { get; init; } = new();

    public AppearanceSettings Appearance { get; init; } = new();

    public UpdateSettings Updates { get; init; } = new();
}

/// <summary>Whether the app asks GitHub for a newer release, and a release the user chose to skip.</summary>
public sealed record UpdateSettings
{
    /// <summary>Look for a new release a few seconds after start. Only GitHub's release list is read; nothing is sent.</summary>
    public bool CheckAutomatically { get; init; } = true;

    /// <summary>"1.1.0": not announced again on start (a manual check still shows it). A newer release is announced again.</summary>
    public string? SkippedVersion { get; init; }
}

/// <summary>How the app looks. The theme list lives in the UI layer; Core only keeps the chosen id.</summary>
public sealed record AppearanceSettings
{
    /// <summary>Follow the Windows light/dark setting (Nightshift Açık / Koyu).</summary>
    public const string SystemThemeId = "system";

    /// <summary>The user's own colors (see <see cref="Custom"/>).</summary>
    public const string CustomThemeId = "custom";

    public const string DefaultThemeId = "nightshift-dark";

    /// <summary>A theme id from the design system, <see cref="SystemThemeId"/> or <see cref="CustomThemeId"/>. An unknown id falls back to the default when applied.</summary>
    public string ThemeId { get; init; } = DefaultThemeId;

    /// <summary>The user's own theme. Kept even while another theme is selected, so switching back does not lose it.</summary>
    public CustomThemeSettings? Custom { get; init; }
}

/// <summary>A theme the user made: every color token (shadcn variable names, "--primary"). The corner radius is not part of it: it is fixed by the design.</summary>
public sealed record CustomThemeSettings
{
    public const string Light = "light";

    public const string Dark = "dark";

    /// <summary><see cref="Light"/> or <see cref="Dark"/>: which side of Windows' title bar and system dialogs it matches.</summary>
    public string Mode { get; init; } = Dark;

    /// <summary>Token name to "#rrggbb" or "#rrggbbaa".</summary>
    public IReadOnlyDictionary<string, string> Tokens { get; init; } = new Dictionary<string, string>();
}

/// <summary>Thresholds used by the classifier.</summary>
public sealed record ScanSettings
{
    /// <summary>Files at least this large are listed as "large files" (Level 3).</summary>
    public int LargeFileThresholdMb { get; init; } = 500;

    /// <summary>Installers/archives in Downloads untouched for this long are listed (Level 3).</summary>
    public int OldDownloadAgeDays { get; init; } = 30;

    /// <summary>Files not opened or modified for this long are listed (Level 3).</summary>
    public int StaleFileAgeDays { get; init; } = 180;

    /// <summary>
    /// Unused files smaller than this are not listed: without a floor a disk holds millions of
    /// old small files, and they free little space.
    /// </summary>
    public int StaleFileMinSizeMb { get; init; } = 100;

    /// <summary>Log files older than this are safe to delete (Level 1).</summary>
    public int OldLogAgeDays { get; init; } = 14;

    /// <summary>Build output of projects untouched for this long is offered for cleanup (Level 2).</summary>
    public int InactiveProjectAgeDays { get; init; } = 30;

    /// <summary>Smaller files are ignored by duplicate detection.</summary>
    public int DuplicateMinSizeKb { get; init; } = 1024;

    /// <summary>
    /// Look for duplicate files after the scan. It reads and hashes every file of the same size,
    /// which is the longest part of the analysis on a full disk.
    /// </summary>
    public bool FindDuplicates { get; init; } = true;

    /// <summary>Look for application data left behind by programs that are no longer installed (Level 3).</summary>
    public bool FindOrphanedAppData { get; init; } = true;
}

public enum DeleteMode
{
    /// <summary>Move to the Recycle Bin (default, reversible).</summary>
    RecycleBin,

    /// <summary>Delete permanently (Shift+Delete equivalent).</summary>
    Permanent,
}

public sealed record CleanupSettings
{
    public DeleteMode DefaultMode { get; init; } = DeleteMode.RecycleBin;

    /// <summary>
    /// Delete Level 1–2 items (temporary files and caches) permanently even when the default
    /// mode is the Recycle Bin, so the space is actually freed. Off by default.
    /// </summary>
    public bool DeleteCachesPermanently { get; init; }
}

/// <summary>The user's part of the exclusion list.</summary>
public sealed record ExclusionSettings
{
    /// <summary>Rules the user added.</summary>
    public IReadOnlyList<ExclusionRule> UserRules { get; init; } = [];

    /// <summary>Changes to built-in rules, keyed by built-in rule id.</summary>
    public IReadOnlyDictionary<string, BuiltInExclusionOverride> BuiltInOverrides { get; init; } =
        new Dictionary<string, BuiltInExclusionOverride>();

    /// <summary>Built-in rules with the user's overrides applied, followed by the user's rules.</summary>
    public IReadOnlyList<ExclusionRule> ComposeWith(IEnumerable<ExclusionRule> builtInRules)
    {
        ArgumentNullException.ThrowIfNull(builtInRules);
        var result = new List<ExclusionRule>();

        foreach (var rule in builtInRules)
        {
            result.Add(BuiltInOverrides.TryGetValue(rule.Id, out var change)
                ? rule with { IsEnabled = change.IsEnabled ?? rule.IsEnabled, Mode = change.Mode ?? rule.Mode }
                : rule);
        }

        result.AddRange(UserRules.Select(rule => rule with { IsBuiltIn = false, AllowedSubpaths = [] }));
        return result;
    }
}

/// <summary>A user's change to a built-in rule; <c>null</c> keeps the built-in value.</summary>
public sealed record BuiltInExclusionOverride
{
    public bool? IsEnabled { get; init; }

    public ExclusionMode? Mode { get; init; }
}
