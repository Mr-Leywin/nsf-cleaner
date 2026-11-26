using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using NsfCleaner.Core.Exclusions;
using NsfCleaner.UI.Services;

namespace NsfCleaner.UI.ViewModels.Exclusions;

/// <summary>A heading inside the built-in rules list ("Kişisel klasörler").</summary>
public sealed record RuleGroupHeader(string Title, string Description)
{
    /// <summary>Read by screen readers for this list item.</summary>
    public override string ToString() => Title;
}

/// <summary>One exclusion rule on the exclusions page.</summary>
public sealed class ExclusionRuleViewModel(ExclusionsViewModel owner, ExclusionRule rule) : ObservableObject
{
    public ExclusionsViewModel Owner { get; } = owner;

    public ExclusionRule Rule { get; } = rule;

    public string Id => Rule.Id;

    public bool IsBuiltIn => Rule.IsBuiltIn;

    public string Name => ExclusionEditor.DisplayName(Rule);

    /// <summary>The path (or what an extension / Git rule covers) under the name.</summary>
    public string Detail => Rule.Kind switch
    {
        ExclusionKind.Extension => $"*{Rule.Value} uzantılı tüm dosyalar",
        ExclusionKind.GitRepositories => "Git depolarındaki kaynak dosyalar; bin, obj, node_modules gibi derleme çıktıları hariç",
        _ => Rule.Value,
    };

    public string KindText => Rule.Kind switch
    {
        ExclusionKind.Folder => "Klasör",
        ExclusionKind.File => "Dosya",
        ExclusionKind.Extension => "Uzantı",
        _ => "Git",
    };

    public string Glyph => Rule.Kind switch
    {
        ExclusionKind.Folder => "",
        ExclusionKind.File => "",
        ExclusionKind.Extension => "",
        _ => "",
    };

    /// <summary>The folder or file of a path rule does not exist on this computer.</summary>
    public bool IsMissing => Rule.Kind switch
    {
        ExclusionKind.Folder => !Directory.Exists(Expand(Rule.Value)),
        ExclusionKind.File => !File.Exists(Expand(Rule.Value)),
        _ => false,
    };

    public bool HasLocation => Rule.Kind is ExclusionKind.Folder or ExclusionKind.File && !IsMissing;

    /// <summary>Built-in rules that keep cache sub-folders cleanable (browser profiles, LocalLow).</summary>
    public bool HasCarveOuts => Rule.AllowedSubpaths.Count > 0;

    public bool IsEnabled
    {
        get => Rule.IsEnabled;
        set
        {
            if (value != Rule.IsEnabled)
            {
                _ = Owner.SetEnabledAsync(this, value);
            }
        }
    }

    public bool IsSkipMode
    {
        get => Rule.Mode == ExclusionMode.SkipScan;
        set
        {
            if (value && Rule.Mode != ExclusionMode.SkipScan)
            {
                Owner.SetMode(this, ExclusionMode.SkipScan);
            }
        }
    }

    public bool IsLockMode
    {
        get => Rule.Mode == ExclusionMode.LockDeletion;
        set
        {
            if (value && Rule.Mode != ExclusionMode.LockDeletion)
            {
                Owner.SetMode(this, ExclusionMode.LockDeletion);
            }
        }
    }

    public string ModeText => ExclusionEditor.DescribeMode(Rule.Mode);

    /// <summary>Read by screen readers for this list item.</summary>
    public override string ToString() => $"{Name}, {KindText}, {(IsEnabled ? "açık" : "kapalı")}, {ModeText}";

    /// <summary>Tells the bound controls to read the values again (after a change was refused).</summary>
    internal void Refresh() => OnPropertyChanged(string.Empty);

    private static string Expand(string value) => Environment.ExpandEnvironmentVariables(value);
}
