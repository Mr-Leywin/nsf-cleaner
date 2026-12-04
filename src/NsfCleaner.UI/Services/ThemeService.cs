using System.Windows;
using System.Windows.Media;
using Nightshift.Design.Wpf;
using NsfCleaner.Core.Config;

namespace NsfCleaner.UI.Services;

/// <summary>
/// Applies the theme chosen in the settings (a Nightshift theme, "system" to follow Windows light/dark, or the user's own
/// colors) at start and whenever the setting changes. The Görünüm page also previews a custom theme through here while
/// the user edits it, before the debounced save.
/// </summary>
public sealed class ThemeService
{
    private readonly SettingsService _settings;
    private string? _applied;
    private bool _started;

    public ThemeService(SettingsService settings)
    {
        _settings = settings;
        _settings.Changed += (_, _) => OnSettingsChanged();
    }

    /// <summary>Applies the saved theme. Call before the first window is created.</summary>
    public void Start()
    {
        NsThemeManager.Initialize(Application.Current, AppearanceSettings.DefaultThemeId);
        NsThemeManager.ThemeChanged += OnThemeChanged;
        _started = true;
        Apply();
    }

    // Settings can change from any thread; the theme is applied on the UI thread, and only once the service has started.
    private void OnSettingsChanged()
    {
        if (!_started || Application.Current is not { } app)
        {
            return;
        }

        if (app.Dispatcher.CheckAccess())
        {
            Apply();
        }
        else
        {
            app.Dispatcher.BeginInvoke(Apply);
        }
    }

    /// <summary>Shows the user's colors right away (no save). Saving the same colors afterwards changes nothing visible.</summary>
    public void PreviewCustom(CustomThemeSettings custom)
    {
        NsThemeManager.StopFollowingSystem();
        _applied = Key(AppearanceSettings.CustomThemeId, custom);
        NsThemeManager.ApplyTokens("Özel tema", custom.Mode, Complete(custom));
    }

    /// <summary>The 36 tokens of a custom theme; anything it does not define comes from Nightshift Koyu / Açık.</summary>
    public static Dictionary<string, string> Complete(CustomThemeSettings custom)
    {
        var baseTheme = NsThemeManager.Find(custom.Mode == CustomThemeSettings.Light ? "nightshift-light" : "nightshift-dark")!;
        var tokens = NsThemes.TokensOf(baseTheme);
        foreach (var (name, value) in custom.Tokens)
        {
            if (tokens.ContainsKey(name) && NsColor.Normalize(value) is { } color)
            {
                tokens[name] = color;
            }
        }

        return tokens;
    }

    /// <summary>The theme in effect now: what the app looks like, whichever way it got there.</summary>
    public static NsTheme? Current => NsThemeManager.Current;

    private static string Key(string id, CustomThemeSettings? custom) =>
        id == AppearanceSettings.CustomThemeId && custom is not null
            ? $"custom|{custom.Mode}|{string.Join(',', custom.Tokens.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => $"{t.Key}={t.Value}"))}"
            : id;

    private void Apply()
    {
        var appearance = _settings.Current.Appearance;
        var key = Key(appearance.ThemeId, appearance.Custom);
        if (key == _applied)
        {
            return;
        }

        _applied = key;
        if (appearance.ThemeId == AppearanceSettings.SystemThemeId || appearance.ThemeId.StartsWith(AppearanceSettings.SystemThemeId + ":", StringComparison.Ordinal))
        {
            // "system" follows Nightshift Açık/Koyu; "system:classic" follows Klasik Açık/Koyu.
            var pair = appearance.ThemeId.Length > AppearanceSettings.SystemThemeId.Length ? appearance.ThemeId[(AppearanceSettings.SystemThemeId.Length + 1)..] : "nightshift";
            NsThemeManager.FollowSystem(Array.Exists(NsThemes.Pairs, p => p.Id == pair) ? pair : "nightshift");
            return;
        }

        NsThemeManager.StopFollowingSystem();
        if (appearance.ThemeId == AppearanceSettings.CustomThemeId && appearance.Custom is { } custom)
        {
            NsThemeManager.ApplyTokens("Özel tema", custom.Mode, Complete(custom));
            return;
        }

        NsThemeManager.Apply(NsThemeManager.Find(appearance.ThemeId) ?? NsThemeManager.Find(AppearanceSettings.DefaultThemeId)!);
    }

    // System-drawn fillers (e.g. the corner between two scrollbars) take the theme background.
    private static void OnThemeChanged(NsTheme theme)
    {
        var background = (Color)Application.Current.FindResource("Color.Background");
        var brush = new SolidColorBrush(background);
        brush.Freeze();
        Application.Current.Resources[SystemColors.ControlBrushKey] = brush;
    }
}
