using NsfCleaner.Core.Exclusions;

namespace NsfCleaner.Core.Config;

/// <summary>
/// Repairs settings read from disk: clamps numbers, resets unknown enum values and drops
/// exclusion entries that cannot be used. Never throws — a hand-edited file should cost
/// the user one bad entry, not all of their settings.
/// </summary>
public static class SettingsValidator
{
    /// <summary>Allowed range of the day thresholds.</summary>
    public static (int Min, int Max) DaysRange { get; } = (1, 3650);

    /// <summary>Allowed range of the megabyte thresholds.</summary>
    public static (int Min, int Max) MegabytesRange { get; } = (1, 1_048_576);

    /// <summary>Allowed range of the duplicate size floor in kilobytes.</summary>
    public static (int Min, int Max) DuplicateKilobytesRange { get; } = (1, 10_485_760);

    public static (AppSettings Settings, IReadOnlyList<string> Issues) Normalize(AppSettings? input)
    {
        var issues = new List<string>();
        input ??= AppSettings.Default;

        var scan = input.Scan ?? new ScanSettings();
        scan = scan with
        {
            LargeFileThresholdMb = Clamp(scan.LargeFileThresholdMb, MegabytesRange, "scan.largeFileThresholdMb", issues),
            OldDownloadAgeDays = Clamp(scan.OldDownloadAgeDays, DaysRange, "scan.oldDownloadAgeDays", issues),
            StaleFileAgeDays = Clamp(scan.StaleFileAgeDays, DaysRange, "scan.staleFileAgeDays", issues),
            StaleFileMinSizeMb = Clamp(scan.StaleFileMinSizeMb, MegabytesRange, "scan.staleFileMinSizeMb", issues),
            OldLogAgeDays = Clamp(scan.OldLogAgeDays, DaysRange, "scan.oldLogAgeDays", issues),
            InactiveProjectAgeDays = Clamp(scan.InactiveProjectAgeDays, DaysRange, "scan.inactiveProjectAgeDays", issues),
            DuplicateMinSizeKb = Clamp(scan.DuplicateMinSizeKb, DuplicateKilobytesRange, "scan.duplicateMinSizeKb", issues),
        };

        var cleanup = input.Cleanup ?? new CleanupSettings();
        if (!Enum.IsDefined(cleanup.DefaultMode))
        {
            issues.Add($"cleanup.defaultMode '{cleanup.DefaultMode}' is unknown; using RecycleBin");
            cleanup = cleanup with { DefaultMode = DeleteMode.RecycleBin };
        }

        var appearance = NormalizeAppearance(input.Appearance ?? new AppearanceSettings(), issues);

        var exclusions = input.Exclusions ?? new ExclusionSettings();
        var userRules = new List<ExclusionRule>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in exclusions.UserRules ?? [])
        {
            if (rule is null)
            {
                continue;
            }

            if (!ExclusionRuleValidator.TryNormalizeUserRule(rule, out var normalized, out var error))
            {
                issues.Add($"exclusion '{rule.Value}' dropped: {error}");
                continue;
            }

            if (!seenIds.Add(normalized.Id))
            {
                normalized = normalized with { Id = Guid.NewGuid().ToString("N") };
                seenIds.Add(normalized.Id);
            }

            userRules.Add(normalized);
        }

        var overrides = new Dictionary<string, BuiltInExclusionOverride>(StringComparer.Ordinal);
        foreach (var (id, change) in exclusions.BuiltInOverrides ?? new Dictionary<string, BuiltInExclusionOverride>())
        {
            if (change is null || !id.StartsWith(BuiltInExclusions.IdPrefix, StringComparison.Ordinal))
            {
                issues.Add($"override '{id}' dropped");
                continue;
            }

            overrides[id] = change.Mode is { } mode && !Enum.IsDefined(mode) ? change with { Mode = null } : change;
        }

        if (input.SchemaVersion > AppSettings.CurrentSchemaVersion)
        {
            issues.Add($"settings were written by a newer version (schema {input.SchemaVersion})");
        }

        var settings = new AppSettings
        {
            SchemaVersion = AppSettings.CurrentSchemaVersion,
            Scan = scan,
            Cleanup = cleanup,
            Appearance = appearance,
            Updates = NormalizeUpdates(input.Updates),
            Exclusions = new ExclusionSettings { UserRules = userRules, BuiltInOverrides = overrides },
        };

        return (settings, issues);
    }

    private static UpdateSettings NormalizeUpdates(UpdateSettings? updates)
    {
        updates ??= new UpdateSettings();
        return Updates.UpdateVersions.TryParse(updates.SkippedVersion, out var skipped)
            ? updates with { SkippedVersion = Updates.UpdateVersions.Format(skipped) }
            : updates with { SkippedVersion = null };
    }

    private static AppearanceSettings NormalizeAppearance(AppearanceSettings appearance, List<string> issues)
    {
        var id = appearance.ThemeId?.Trim();
        if (string.IsNullOrEmpty(id) || id.Length > 64)
        {
            issues.Add("appearance.themeId is empty or too long; using the default theme");
            id = AppearanceSettings.DefaultThemeId;
        }

        CustomThemeSettings? custom = null;
        if (appearance.Custom is { } given)
        {
            var mode = given.Mode is CustomThemeSettings.Light or CustomThemeSettings.Dark ? given.Mode : CustomThemeSettings.Dark;
            if (mode != given.Mode)
            {
                issues.Add($"appearance.custom.mode '{given.Mode}' is unknown; using dark");
            }

            var tokens = new Dictionary<string, string>();
            foreach (var (name, value) in (given.Tokens ?? new Dictionary<string, string>()).Take(64))
            {
                if (IsTokenName(name) && IsHexColor(value))
                {
                    tokens[name] = value.ToLowerInvariant();
                }
                else
                {
                    issues.Add($"appearance.custom token '{name}' dropped: not a valid name or #rrggbb(aa) color");
                }
            }

            custom = new CustomThemeSettings { Mode = mode, Tokens = tokens };
        }

        if (id == AppearanceSettings.CustomThemeId && custom is null)
        {
            issues.Add("appearance.themeId is 'custom' but there is no custom theme; using the default theme");
            id = AppearanceSettings.DefaultThemeId;
        }

        return appearance with { ThemeId = id, Custom = custom };
    }

    private static bool IsTokenName(string? name) =>
        name is { Length: > 2 and <= 40 } && name.StartsWith("--", StringComparison.Ordinal) && name.Skip(2).All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');

    private static bool IsHexColor(string? value) =>
        value is { Length: 7 or 9 } && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit);

    private static int Clamp(int value, (int Min, int Max) range, string name, List<string> issues)
    {
        var clamped = Math.Clamp(value, range.Min, range.Max);
        if (clamped != value)
        {
            issues.Add($"{name} {value} is out of range; using {clamped}");
        }

        return clamped;
    }
}
