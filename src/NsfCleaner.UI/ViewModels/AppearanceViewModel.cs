using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nightshift.Design.Wpf;
using NsfCleaner.Core.Config;
using NsfCleaner.UI.Services;

namespace NsfCleaner.UI.ViewModels;

/// <summary>One entry of a theme list.</summary>
public sealed record ThemeChoice(string Id, string Name)
{
    /// <summary>The combo box shows the selected item with this text.</summary>
    public override string ToString() => Name;
}

/// <summary>A theme card on the Görünüm page: a small picture, a name and whether it is the one in use.</summary>
public sealed partial class ThemeTileViewModel : ObservableObject
{
    public ThemeTileViewModel(string id, string name, string hint, NsTheme theme, NsTheme? split = null)
    {
        Id = id;
        Name = name;
        Hint = hint;
        Theme = theme;
        SplitTheme = split;
    }

    public string Id { get; }

    public string Name { get; }

    public string Hint { get; }

    public NsTheme Theme { get; }

    /// <summary>For "follows Windows": the dark theme, drawn diagonally into the light one.</summary>
    public NsTheme? SplitTheme { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>Read by screen readers for this tile.</summary>
    public override string ToString() => $"{Name}, {Hint}{(IsSelected ? ", seçili" : string.Empty)}";
}

public sealed class ThemeSectionViewModel(string title, IReadOnlyList<ThemeTileViewModel> tiles)
{
    public string Title { get; } = title;

    public IReadOnlyList<ThemeTileViewModel> Tiles { get; } = tiles;
}

/// <summary>One color of the editor: a picker, a text box for the code and the token's description.</summary>
public sealed partial class TokenRowViewModel : ObservableObject
{
    private readonly Action<string, string> _edited;
    private string _text;
    private bool _loading;
    private bool _fromText;

    public TokenRowViewModel(NsTokenInfo info, string value, Action<string, string> edited)
    {
        Info = info;
        _edited = edited;
        _loading = true;   // the starting value is not an edit
        Value = value;
        _loading = false;
        _text = value;
    }

    public NsTokenInfo Info { get; }

    public string Name => Info.Name;

    public string Label => Info.Label;

    public string Description => Info.Description;

    /// <summary>The color as "#rrggbb" or "#rrggbbaa".</summary>
    [ObservableProperty]
    public partial string Value { get; set; }

    [ObservableProperty]
    public partial bool IsInvalid { get; set; }

    /// <summary>What the user types; any notation the editor understands (#2563EB, 2563EB, #FFF, 37,99,235…).</summary>
    public string Text
    {
        get => _text;
        set
        {
            if (_text == value)
            {
                return;
            }

            _text = value;
            OnPropertyChanged();
            var color = NsColor.Normalize(value);
            IsInvalid = color is null;
            if (color is not null && color != Value)
            {
                _fromText = true;
                Value = color;
                _fromText = false;
            }
        }
    }

    partial void OnValueChanged(string value)
    {
        if (!_fromText && _text != value)
        {
            _text = value;
            IsInvalid = false;
            OnPropertyChanged(nameof(Text));
        }

        if (!_loading)
        {
            _edited(Name, value);
        }
    }

    /// <summary>Puts a value in without reporting it as an edit.</summary>
    internal void Load(string value)
    {
        _loading = true;
        Value = value;
        _text = value;
        IsInvalid = false;
        OnPropertyChanged(nameof(Text));
        _loading = false;
    }

    /// <summary>The text box lost focus: show the color actually in use instead of half-typed or invalid text.</summary>
    public void RevertText()
    {
        _text = Value;
        IsInvalid = false;
        OnPropertyChanged(nameof(Text));
    }
}

public sealed class TokenGroupViewModel(string title, IReadOnlyList<TokenRowViewModel> rows)
{
    public string Title { get; } = title;

    public IReadOnlyList<TokenRowViewModel> Rows { get; } = rows;
}

/// <summary>
/// The Görünüm page: pick a theme (Nightshift, Klasik, ready-made ones, or "system"), or make your own by editing every
/// color token. Editing applies at once and is saved a moment after the last change.
/// </summary>
public sealed partial class AppearanceViewModel : PageViewModel
{
    private readonly SettingsService _settings;
    private readonly ThemeService _theme;
    private readonly Dictionary<string, ThemeTileViewModel> _tiles = [];
    private readonly Dictionary<string, TokenRowViewModel> _rows = [];
    private readonly DispatcherTimer? _saveTimer;
    private Dictionary<string, string> _tokens = [];
    private string _mode = CustomThemeSettings.Dark;
    private CustomThemeSettings? _pending;
    private bool _saving;

    public AppearanceViewModel(SettingsService settings, ThemeService theme)
    {
        _settings = settings;
        _theme = theme;
        if (Dispatcher.CurrentDispatcher is { } dispatcher)
        {
            _saveTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) => FlushPendingSave(), dispatcher);
            _saveTimer.Stop();
        }

        ThemeTileViewModel Tile(string id, string name, string hint, string themeId, string? splitId = null)
        {
            var tile = new ThemeTileViewModel(id, name, hint, NsThemeManager.Find(themeId)!, splitId is null ? null : NsThemeManager.Find(splitId));
            _tiles[id] = tile;
            return tile;
        }

        static string Hint(NsTheme t) => t.IsDark ? "Koyu" : "Açık";
        var inFamily = new HashSet<string>();
        var sections = new List<ThemeSectionViewModel>();
        foreach (var pair in NsThemes.Pairs)
        {
            inFamily.Add(pair.LightId);
            inFamily.Add(pair.DarkId);
            var light = NsThemeManager.Find(pair.LightId)!;
            var dark = NsThemeManager.Find(pair.DarkId)!;
            var systemId = pair.Id == "nightshift" ? AppearanceSettings.SystemThemeId : $"{AppearanceSettings.SystemThemeId}:{pair.Id}";
            sections.Add(new ThemeSectionViewModel(pair.Id == "nightshift" ? pair.Name.ToUpperInvariant() : pair.Name.ToUpper(CultureInfo.GetCultureInfo("tr-TR")),
            [
                Tile(systemId, $"{pair.Name} Sistem", "Cihazı izler", pair.LightId, pair.DarkId),
                Tile(light.Id, light.Name, Hint(light), light.Id),
                Tile(dark.Id, dark.Name, Hint(dark), dark.Id),
            ]));
        }

        sections.Add(new ThemeSectionViewModel("HAZIR TEMALAR", [.. NsThemes.All.Where(t => !inFamily.Contains(t.Id)).Select(t => Tile(t.Id, t.Name, Hint(t), t.Id))]));
        Sections = sections;

        StartChoices = [.. NsThemes.All.Select(t => new ThemeChoice(t.Id, t.Name))];
        StartId = "nightshift-dark";

        var groups = new List<TokenGroupViewModel>();
        foreach (var group in NsTokenCatalog.Groups)
        {
            var rows = new List<TokenRowViewModel>();
            foreach (var info in group.Tokens)
            {
                var row = new TokenRowViewModel(info, "#000000", OnTokenEdited);
                _rows[info.Name] = row;
                rows.Add(row);
            }

            groups.Add(new TokenGroupViewModel(group.Title.ToUpper(CultureInfo.GetCultureInfo("tr-TR")), rows));
        }

        Groups = groups;
        _settings.AppearanceChanged += OnSettingsChanged;
        Load();
    }

    public override string Title => "Görünüm";

    public override string Description => "Hazır bir tema seç ya da her rengi kendin belirle. Değişiklik hemen uygulanır ve bu bilgisayarda saklanır.";

    public override string IconGlyph => "";

    public IReadOnlyList<ThemeSectionViewModel> Sections { get; }

    public IReadOnlyList<TokenGroupViewModel> Groups { get; }

    public IReadOnlyList<ThemeChoice> StartChoices { get; }

    [ObservableProperty]
    public partial string StartId { get; set; }

    /// <summary>The user's theme card (shown first, only once there is a custom theme).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustom))]
    public partial ThemeTileViewModel? CustomTile { get; private set; }

    public bool HasCustom => CustomTile is not null;

    public bool IsLightMode
    {
        get => _mode == CustomThemeSettings.Light;
        set
        {
            if (value && _mode != CustomThemeSettings.Light)
            {
                _mode = CustomThemeSettings.Light;
                OnModeChanged();
                Commit();
            }
        }
    }

    public bool IsDarkMode
    {
        get => _mode == CustomThemeSettings.Dark;
        set
        {
            if (value && _mode != CustomThemeSettings.Dark)
            {
                _mode = CustomThemeSettings.Dark;
                OnModeChanged();
                Commit();
            }
        }
    }

    /// <summary>Contrast problems of the colors being edited (text on its surface below 4.5:1).</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> AuditFailures { get; private set; } = [];

    public bool AuditOk => AuditFailures.Count == 0;

    public string AuditText => AuditOk
        ? "Okunaklı: tüm yazı ve arka plan çiftleri 4,5:1 oranını karşılıyor (WCAG AA)."
        : $"{AuditFailures.Count} çift 4,5:1 oranının altında (WCAG AA):";

    [ObservableProperty]
    public partial string ImportText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ImportError { get; private set; }

    [ObservableProperty]
    public partial string? StatusMessage { get; set; }

    [RelayCommand]
    private void SelectTheme(string? id)
    {
        if (string.IsNullOrEmpty(id) || (id == AppearanceSettings.CustomThemeId && _settings.Current.Appearance.Custom is null))
        {
            return;
        }

        FlushPendingSave();
        Save(s => s with { Appearance = s.Appearance with { ThemeId = id } }, "Tema değişti.");
    }

    /// <summary>"Şundan başla": copies a ready-made theme into the editor as the user's own.</summary>
    [RelayCommand]
    private void CopyFromTheme()
    {
        if (NsThemeManager.Find(StartId) is not { } source)
        {
            return;
        }

        _mode = source.Mode;
        _tokens = NsThemes.TokensOf(source);
        PushToEditor();
        Commit();
        StatusMessage = $"“{source.Name}” özel temaya kopyalandı.";
    }

    [RelayCommand]
    private void CopyJson()
    {
        try
        {
            Clipboard.SetText(NsThemes.ToJson(_mode, _tokens));
            StatusMessage = "JSON panoya kopyalandı.";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            StatusMessage = "Pano şu anda kullanılamıyor, tekrar dene.";
        }
    }

    [RelayCommand]
    private void ImportJson()
    {
        if (!NsThemes.TryParseJson(ImportText, _tokens, out var mode, out var tokens))
        {
            ImportError = true;
            return;
        }

        ImportError = false;
        _mode = mode;
        _tokens = tokens;
        ImportText = string.Empty;
        PushToEditor();
        Commit();
        StatusMessage = "Tema içe aktarıldı. Eksik ya da geçersiz renkler mevcut temadan alındı.";
    }

    [RelayCommand]
    private void DeleteCustom()
    {
        _pending = null;
        _saveTimer?.Stop();
        if (_settings.Current.Appearance.Custom is null && CustomTile is null)
        {
            return;
        }

        Save(
            s => s with
            {
                Appearance = new AppearanceSettings
                {
                    ThemeId = s.Appearance.ThemeId == AppearanceSettings.CustomThemeId ? AppearanceSettings.DefaultThemeId : s.Appearance.ThemeId,
                    Custom = null,
                },
            },
            "Özel tema silindi.");
    }

    [RelayCommand]
    private void DismissStatus() => StatusMessage = null;

    public override void OnNavigatedFrom() => FlushPendingSave();

    /// <summary>Saves an edit that is still waiting for its delay (also used when leaving the page).</summary>
    public void FlushPendingSave()
    {
        _saveTimer?.Stop();
        if (_pending is not { } custom)
        {
            return;
        }

        _pending = null;
        Save(s => s with { Appearance = s.Appearance with { ThemeId = AppearanceSettings.CustomThemeId, Custom = custom } }, null);
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (!_saving)
        {
            Load();
        }
    }

    private bool Save(Func<AppSettings, AppSettings> change, string? message)
    {
        _saving = true;
        try
        {
            _settings.Update(change);
            StatusMessage = message;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = $"Ayarlar kaydedilemedi: {ex.Message}";
            return false;
        }
        finally
        {
            _saving = false;
            Load();
        }
    }

    /// <summary>Settings to screen: which card is selected and what the editor shows.</summary>
    private void Load()
    {
        var appearance = _settings.Current.Appearance;
        foreach (var tile in _tiles.Values)
        {
            tile.IsSelected = tile.Id == appearance.ThemeId;
        }

        CustomTile = appearance.Custom is { } custom ? CustomTileFor(custom, appearance.ThemeId == AppearanceSettings.CustomThemeId) : null;
        if (_pending is null)
        {
            if (appearance.ThemeId == AppearanceSettings.CustomThemeId && appearance.Custom is { } editing)
            {
                _mode = editing.Mode;
                _tokens = ThemeService.Complete(editing);
            }
            else
            {
                // A concrete theme is read from the settings; "system" shows whichever of its two themes Windows picked.
                var current = NsThemeManager.Find(appearance.ThemeId) ?? ThemeService.Current ?? NsThemeManager.Find(AppearanceSettings.DefaultThemeId)!;
                _mode = current.Mode;
                _tokens = NsThemes.TokensOf(current);
            }

            PushToEditor();
        }
    }

    private ThemeTileViewModel CustomTileFor(CustomThemeSettings custom, bool selected) =>
        new(AppearanceSettings.CustomThemeId, "Özel tema", custom.Mode == CustomThemeSettings.Dark ? "Koyu" : "Açık",
            NsThemes.FromTokens("custom", "Özel tema", custom.Mode, ThemeService.Complete(custom))) { IsSelected = selected };

    private void PushToEditor()
    {
        foreach (var (name, row) in _rows)
        {
            row.Load(_tokens[name]);
        }

        OnModeChanged();
        UpdateAudit();
    }

    private void OnModeChanged()
    {
        OnPropertyChanged(nameof(IsLightMode));
        OnPropertyChanged(nameof(IsDarkMode));
    }

    private void OnTokenEdited(string name, string value)
    {
        _tokens[name] = value;
        Commit();
    }

    /// <summary>An edit: show it now, mark the custom theme as the selected one, save shortly.</summary>
    private void Commit()
    {
        var custom = new CustomThemeSettings { Mode = _mode, Tokens = new Dictionary<string, string>(_tokens) };
        _theme.PreviewCustom(custom);
        foreach (var tile in _tiles.Values)
        {
            tile.IsSelected = false;
        }

        CustomTile = CustomTileFor(custom, selected: true);
        UpdateAudit();
        _pending = custom;
        _saveTimer?.Stop();
        _saveTimer?.Start();
    }

    private void UpdateAudit()
    {
        AuditFailures = [.. NsThemes.Audit(_tokens).Where(a => !a.Ok).Select(a => $"{a.Label}: {a.Ratio.ToString("0.00", CultureInfo.GetCultureInfo("tr-TR"))}:1")];
        OnPropertyChanged(nameof(AuditOk));
        OnPropertyChanged(nameof(AuditText));
    }
}
