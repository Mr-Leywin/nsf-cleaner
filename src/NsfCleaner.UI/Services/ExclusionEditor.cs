using System.IO;
using NsfCleaner.Core.Config;
using NsfCleaner.Core.Exclusions;
using NsfCleaner.Core.Paths;
using static NsfCleaner.Core.Paths.PathComparison;

namespace NsfCleaner.UI.Services;

public enum ExclusionChange
{
    Added,

    /// <summary>The same item was already excluded with another mode; its mode was changed.</summary>
    ModeChanged,

    AlreadyPresent,
    Invalid,
    SaveFailed,
}

/// <param name="Message">What happened, in Turkish, for a status line.</param>
public sealed record ExclusionChangeResult(ExclusionChange Change, ExclusionRule? Rule, string Message)
{
    public bool Succeeded => Change is ExclusionChange.Added or ExclusionChange.ModeChanged;
}

/// <summary>
/// The one place that changes exclusions (results, disk analysis and the exclusions page all
/// use it): validates, avoids duplicates, saves at once through <see cref="SettingsService"/>.
/// </summary>
public sealed class ExclusionEditor(SettingsService settings, SystemPaths paths)
{
    /// <summary>The built-in rules with the user's overrides applied.</summary>
    public IReadOnlyList<ExclusionRule> BuiltInRules =>
        [.. settings.Current.Exclusions.ComposeWith(BuiltInExclusions.Create(paths)).Where(r => r.IsBuiltIn)];

    /// <summary>The built-in rules as shipped, for comparison with the overrides.</summary>
    public IReadOnlyList<ExclusionRule> DefaultBuiltInRules => BuiltInExclusions.Create(paths);

    public IReadOnlyList<ExclusionRule> UserRules => settings.Current.Exclusions.UserRules;

    public static string DescribeMode(ExclusionMode mode) => mode == ExclusionMode.SkipScan
        ? "Taramadan tamamen atla"
        : "Sadece silmeye karşı kilitle";

    /// <summary>Adds a user rule for a folder, a file or an extension.</summary>
    public ExclusionChangeResult Add(ExclusionKind kind, string value, ExclusionMode mode, string? label = null)
    {
        var rule = new ExclusionRule { Kind = kind, Value = value, Mode = mode, Label = label };
        if (!ExclusionRuleValidator.TryNormalizeUserRule(rule, out var normalized, out var error))
        {
            var what = kind == ExclusionKind.Extension ? "uzantı" : "yol";
            return new(ExclusionChange.Invalid, null, $"Geçersiz {what}: {value} ({error})");
        }

        var name = DisplayName(normalized);
        var existing = UserRules.FirstOrDefault(r => r.Kind == normalized.Kind && AreEqual(r.Value, normalized.Value));
        if (existing is not null)
        {
            if (existing.Mode == normalized.Mode && existing.IsEnabled)
            {
                return new(ExclusionChange.AlreadyPresent, existing, $"\"{name}\" zaten istisnalarda.");
            }

            var updated = existing with { Mode = normalized.Mode, IsEnabled = true };
            return Save(s => Replace(s, existing.Id, updated))
                ? new(ExclusionChange.ModeChanged, updated, $"\"{name}\" artık: {DescribeMode(updated.Mode)}.")
                : SaveFailed();
        }

        return Save(s => s with { Exclusions = s.Exclusions with { UserRules = [.. s.Exclusions.UserRules, normalized] } })
            ? new(ExclusionChange.Added, normalized, mode == ExclusionMode.SkipScan
                ? $"\"{name}\" sonraki taramalarda atlanacak ve silinmeyecek."
                : $"\"{name}\" artık silinmeye karşı kilitli.")
            : SaveFailed();
    }

    /// <summary>Adds dropped or picked paths: folders as folder rules, files as file rules.</summary>
    public IReadOnlyList<ExclusionChangeResult> AddPaths(IEnumerable<string> pathsToAdd, ExclusionMode mode) =>
        [.. pathsToAdd.Select(p => Add(Directory.Exists(p) ? ExclusionKind.Folder : ExclusionKind.File, p, mode, Path.GetFileName(p.TrimEnd('\\')) is { Length: > 0 } n ? n : p))];

    public bool UpdateUserRule(string id, Func<ExclusionRule, ExclusionRule> change) =>
        UserRules.FirstOrDefault(r => r.Id == id) is { } rule && Save(s => Replace(s, id, change(rule)));

    /// <summary>Removes a user rule; returns it (and its position) so the removal can be undone.</summary>
    public (ExclusionRule Rule, int Index)? RemoveUserRule(string id)
    {
        var rules = UserRules.ToList();
        var index = rules.FindIndex(r => r.Id == id);
        if (index < 0)
        {
            return null;
        }

        var rule = rules[index];
        rules.RemoveAt(index);
        return Save(s => s with { Exclusions = s.Exclusions with { UserRules = rules } }) ? (rule, index) : null;
    }

    public bool RestoreUserRule(ExclusionRule rule, int index)
    {
        var rules = UserRules.ToList();
        rules.Insert(Math.Clamp(index, 0, rules.Count), rule);
        return Save(s => s with { Exclusions = s.Exclusions with { UserRules = rules } });
    }

    /// <summary>Turns a built-in rule on/off or changes its mode; the shipped values need no override.</summary>
    public bool SetBuiltIn(string id, bool? enabled = null, ExclusionMode? mode = null)
    {
        var shipped = DefaultBuiltInRules.FirstOrDefault(r => r.Id == id);
        if (shipped is null)
        {
            return false;
        }

        return Save(s =>
        {
            var overrides = new Dictionary<string, BuiltInExclusionOverride>(s.Exclusions.BuiltInOverrides, StringComparer.Ordinal);
            var current = overrides.GetValueOrDefault(id) ?? new BuiltInExclusionOverride();
            var next = current with
            {
                IsEnabled = enabled is { } e ? (e == shipped.IsEnabled ? null : e) : current.IsEnabled,
                Mode = mode is { } m ? (m == shipped.Mode ? null : m) : current.Mode,
            };

            if (next.IsEnabled is null && next.Mode is null)
            {
                overrides.Remove(id);
            }
            else
            {
                overrides[id] = next;
            }

            return s with { Exclusions = s.Exclusions with { BuiltInOverrides = overrides } };
        });
    }

    public bool ResetBuiltIns() =>
        Save(s => s with { Exclusions = s.Exclusions with { BuiltInOverrides = new Dictionary<string, BuiltInExclusionOverride>() } });

    public static string DisplayName(ExclusionRule rule) => rule.Kind switch
    {
        ExclusionKind.Extension => rule.Value,
        ExclusionKind.GitRepositories => rule.Label ?? "Git depoları",
        _ => rule.Label is { Length: > 0 } label ? label : rule.Value,
    };

    private static AppSettings Replace(AppSettings s, string id, ExclusionRule rule) =>
        s with { Exclusions = s.Exclusions with { UserRules = [.. s.Exclusions.UserRules.Select(r => r.Id == id ? rule : r)] } };

    private bool Save(Func<AppSettings, AppSettings> change)
    {
        try
        {
            settings.Update(change);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastError = ex.Message;
            return false;
        }
    }

    private ExclusionChangeResult SaveFailed() => new(ExclusionChange.SaveFailed, null, $"Ayarlar kaydedilemedi: {LastError}");

    private string? LastError { get; set; }
}
