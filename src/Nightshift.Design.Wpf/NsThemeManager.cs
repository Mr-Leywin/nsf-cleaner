using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Nightshift.Design.Wpf;

/// <summary>
/// Switches themes while the app runs. <see cref="NsTokens"/> declares every color and brush once; applying a theme
/// replaces their values, so every element that uses them through <c>DynamicResource</c> updates immediately.
/// (WPF freezes brushes held in resource dictionaries, so they cannot be changed in place; a style that must
/// follow theme changes therefore has to say <c>{DynamicResource Brush.X}</c>, not <c>{StaticResource Brush.X}</c>.)
/// </summary>
public static class NsThemeManager
{
    private static Application? _app;
    private static NsThemePair? _following;
    private static readonly List<NsTokens> Dictionaries = new();
    internal const string DefaultThemeId = "nightshift-dark";

    internal static void Register(NsTokens tokens) => Dictionaries.Add(tokens);

    public static NsTheme? Current { get; private set; }
    public static event Action<NsTheme>? ThemeChanged;

    public static NsTheme? Find(string id) => Array.Find(NsThemes.All, t => t.Id == id);

    /// <summary>
    /// Call once at startup (App constructor or OnStartup). Adds the tokens to the application resources
    /// unless App.xaml already merged an <see cref="NsTokens"/>, then applies a theme.
    /// </summary>
    public static void Initialize(Application app, string themeId = DefaultThemeId)
    {
        _app = app;
        if (Dictionaries.Count == 0) app.Resources.MergedDictionaries.Add(new NsTokens());
        Apply(themeId);
    }

    public static void Apply(string themeId)
    {
        var theme = Find(themeId) ?? throw new ArgumentException($"Unknown theme '{themeId}'.", nameof(themeId));
        Apply(theme);
    }

    public static void Apply(NsTheme theme)
    {
        if (_app is null) throw new InvalidOperationException("Call NsThemeManager.Initialize first.");
        Swap(theme);
        Current = theme;
        NsTitleBar.Hook();
        NsTitleBar.ApplyAll();
        ThemeChanged?.Invoke(theme);
    }

    /// <summary>Applies a custom theme, for example one built in the web editor and exported as desktop maps.</summary>
    public static void ApplyCustom(string name, string mode, IReadOnlyDictionary<string, string> colors, IReadOnlyDictionary<string, string> brushes)
    {
        var c = new List<string>(); foreach (var kv in colors) { c.Add(kv.Key); c.Add(kv.Value); }
        var b = new List<string>(); foreach (var kv in brushes) { b.Add(kv.Key); b.Add(kv.Value); }
        Apply(new NsTheme("custom", name, mode, c.ToArray(), b.ToArray()));
    }

    /// <summary>Applies a custom theme made of the 36 color tokens (see <see cref="NsThemes.FromTokens"/>).</summary>
    public static void ApplyTokens(string name, string mode, IReadOnlyDictionary<string, string> tokens) =>
        Apply(NsThemes.FromTokens("custom", name, mode, tokens));

    /// <summary>Follows the Windows light/dark setting, switching between the family's two themes.</summary>
    public static void FollowSystem(string pairId = "nightshift")
    {
        var pair = Array.Find(NsThemes.Pairs, p => p.Id == pairId) ?? throw new ArgumentException($"Unknown pair '{pairId}'.", nameof(pairId));
        _following = pair;
        SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        Apply(SystemIsDark() ? pair.DarkId : pair.LightId);
    }

    public static void StopFollowingSystem()
    {
        _following = null;
        SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
    }

    public static bool SystemIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }

    private static void OnPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (_following is null || (e.Category != UserPreferenceCategory.General && e.Category != UserPreferenceCategory.Color)) return;
        var pair = _following;
        var id = SystemIsDark() ? pair.DarkId : pair.LightId;
        if (Current?.Id == id) return;
        var app = _app;
        if (app is null) return;
        app.Dispatcher.BeginInvoke(() => Apply(id));
    }

    /// <summary>
    /// Puts a theme into every tokens dictionary. Changing hundreds of entries one by one makes WPF walk the whole visual tree
    /// for each of them (seconds on a busy page). So the new values are built in a fresh dictionary off the tree and swapped in
    /// with a single change; only a dictionary that is not part of the application resources is filled in place.
    /// </summary>
    private static void Swap(NsTheme theme)
    {
        var merged = _app?.Resources.MergedDictionaries;
        for (var i = 0; i < Dictionaries.Count; i++)
        {
            var old = Dictionaries[i];
            var at = merged?.IndexOf(old) ?? -1;
            if (at < 0)
            {
                Fill(old, theme);
                continue;
            }

            var fresh = new NsTokens(theme);
            foreach (System.Collections.DictionaryEntry entry in old)
                if (!fresh.Contains(entry.Key)) fresh[entry.Key] = entry.Value;   // fonts and radii: the same instances, nothing to re-measure
            merged![at] = fresh;
            Dictionaries[i] = fresh;
        }
    }

    /// <summary>Writes a theme into one tokens dictionary.</summary>
    internal static void Fill(ResourceDictionary dict, NsTheme theme)
    {
        for (var i = 0; i + 1 < theme.ColorPairs.Length; i += 2)
            dict[theme.ColorPairs[i]] = Parse(theme.ColorPairs[i + 1]);
        for (var i = 0; i + 1 < theme.BrushPairs.Length; i += 2)
        {
            var brush = new SolidColorBrush(Parse(theme.BrushPairs[i + 1]));
            brush.Freeze();
            dict[theme.BrushPairs[i]] = brush;
        }
    }

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}

/// <summary>
/// The Nightshift color and brush resources. Merge it in App.xaml before any style that uses them:
/// <code>&lt;ResourceDictionary.MergedDictionaries&gt;&lt;ns:NsTokens /&gt; ...</code>
/// Keys: Ns.Color.* / Ns.Brush.* (the 36 shadcn tokens), Color.* / Brush.* (NSF Cleaner's names), Ns.CornerRadius*.
/// </summary>
public sealed class NsTokens : ResourceDictionary
{
    public NsTokens()
    {
        NsThemeManager.Fill(this, NsThemeManager.Find(NsThemeManager.DefaultThemeId)!);
        NsThemeManager.Register(this);
        AddFixedResources();
    }

    /// <summary>A copy holding only the given theme's colors and brushes, built off the tree for <see cref="NsThemeManager"/> to swap in.</summary>
    internal NsTokens(NsTheme theme) => NsThemeManager.Fill(this, theme);

    private void AddFixedResources()
    {
        // Corner radius is one fixed value of the design, not part of any theme: nobody changes it, themes do not carry it.
        this["Ns.CornerRadius"] = new CornerRadius(12);
        this["Ns.CornerRadius.Small"] = new CornerRadius(7);
        this["Ns.CornerRadius.Medium"] = new CornerRadius(10);
        this["Ns.CornerRadius.Large"] = new CornerRadius(17);

        // Fonts (not part of a theme). Inter and Source Code Pro are the web library's faces; the rest are fallbacks.
        this["Ns.Font.Sans"] = new System.Windows.Media.FontFamily(new Uri("pack://application:,,,/Nightshift.Design.Wpf;component/Fonts/"), "./#Inter, Segoe UI Variable Text, Segoe UI");
        this["Ns.Font.Mono"] = new System.Windows.Media.FontFamily(new Uri("pack://application:,,,/Nightshift.Design.Wpf;component/Fonts/"), "./#Source Code Pro, Cascadia Mono, Consolas");
        // Names NSF Cleaner's existing styles use.
        this["Font.Text"] = new System.Windows.Media.FontFamily("Segoe UI");
        this["Font.Icon"] = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
    }
}

/// <summary>
/// The Nightshift control styles (buttons, inputs, select, tabs, table, menus, cards, badges...).
/// Merge it in App.xaml after <see cref="NsTokens"/>:
/// <code>&lt;ns:NsTokens /&gt; &lt;ns:NsControls /&gt;</code>
/// </summary>
public sealed class NsControls : ResourceDictionary
{
    public NsControls()
    {
        Source = new Uri("pack://application:,,,/Nightshift.Design.Wpf;component/Themes/Controls.xaml", UriKind.Absolute);
    }
}
