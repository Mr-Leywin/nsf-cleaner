using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NsfCleaner.Core.Exclusions;
using NsfCleaner.UI.Helpers;
using NsfCleaner.UI.Services;
using NsfCleaner.UI.ViewModels.Dialogs;
using NsfCleaner.UI.ViewModels.Exclusions;

namespace NsfCleaner.UI.ViewModels;

/// <summary>
/// The exclusion list: built-in rules (on/off and mode, nothing to type) and the user's own
/// rules, added with the folder/file pickers, by extension or by drag and drop.
/// </summary>
public sealed partial class ExclusionsViewModel : PageViewModel
{
    private static readonly (string Prefix, string Title, string Description)[] Groups =
    [
        ("builtin.personal.", "Kişisel klasörler", "Taranır ve boyutları görünür, ama içindekiler hiçbir zaman silinmek üzere seçilemez."),
        ("builtin.games.", "Oyun kayıtları ve modlar", "Kayıtlı oyunlar, dünyalar ve modlar korunur. LocalLow'daki ekran kartı önbellekleri temizlenebilir kalır."),
        ("builtin.browser.", "Tarayıcı profilleri", "Şifreler, çerezler, yer imleri ve oturumlar korunur; yalnızca önbellek klasörleri temizlenebilir."),
        ("builtin.projects.", "Projeler ve tasarım dosyaları", "Git depolarındaki kaynak dosyalar ve proje/tasarım dosya türleri."),
    ];

    private readonly ExclusionEditor _editor;
    private readonly SettingsService _settings;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private (ExclusionRule Rule, int Index)? _lastRemoved;

    public ExclusionsViewModel(ExclusionEditor editor, SettingsService settings, IDialogService dialogs, IShellService shell, IElevationService elevation)
    {
        _editor = editor;
        _settings = settings;
        _dialogs = dialogs;
        _shell = shell;
        IsElevated = elevation.IsElevated;
        _settings.Changed += (_, _) => Reload(); // also changes made from the results or disk analysis pages
        Reload();
    }

    public override string Title => "İstisnalar";

    public override string Description => "Taranmasını veya silinmesini istemediğin klasörleri, dosyaları ve uzantıları yönet.";

    public override string IconGlyph => "";

    /// <summary>Group headings and built-in rules, in display order.</summary>
    public BulkObservableCollection<object> BuiltInItems { get; } = [];

    public BulkObservableCollection<ExclusionRuleViewModel> UserRules { get; } = [];

    public bool HasUserRules => UserRules.Count > 0;

    /// <summary>Windows blocks drag and drop from Explorer into an elevated app.</summary>
    public bool IsElevated { get; }

    public bool HasOverrides => _settings.Current.Exclusions.BuiltInOverrides.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNewRuleSkip), nameof(IsNewRuleLock))]
    public partial ExclusionMode NewRuleMode { get; set; }

    public bool IsNewRuleSkip { get => NewRuleMode == ExclusionMode.SkipScan; set { if (value) NewRuleMode = ExclusionMode.SkipScan; } }

    public bool IsNewRuleLock { get => NewRuleMode == ExclusionMode.LockDeletion; set { if (value) NewRuleMode = ExclusionMode.LockDeletion; } }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddExtensionCommand))]
    public partial string ExtensionText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? ExtensionError { get; set; }

    [ObservableProperty]
    public partial string? StatusMessage { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoRemoveCommand))]
    public partial bool CanUndo { get; private set; }

    public override void OnNavigatedTo() => Reload();

    /// <summary>Rebuilds both lists from the settings in effect.</summary>
    public void Reload()
    {
        var items = new List<object>();
        var builtIns = _editor.BuiltInRules;
        foreach (var (prefix, title, description) in Groups)
        {
            var inGroup = builtIns.Where(r => r.Id.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            if (inGroup.Count == 0)
            {
                continue;
            }

            items.Add(new RuleGroupHeader(title, description));
            items.AddRange(inGroup.Select(r => new ExclusionRuleViewModel(this, r)));
        }

        BuiltInItems.ReplaceAll(items);
        UserRules.ReplaceAll(_editor.UserRules.Select(r => new ExclusionRuleViewModel(this, r)));
        OnPropertyChanged(nameof(HasUserRules));
        OnPropertyChanged(nameof(HasOverrides));
    }

    // ================================================================== adding

    [RelayCommand]
    private void AddFolders() => AddPaths(_dialogs.PickFolders("İstisnalara eklenecek klasörleri seç"));

    [RelayCommand]
    private void AddFiles() => AddPaths(_dialogs.PickFiles("İstisnalara eklenecek dosyaları seç"));

    /// <summary>Folders and files dropped on the page (or picked).</summary>
    public void AddPaths(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return;
        }

        var results = _editor.AddPaths(paths, NewRuleMode);
        StatusMessage = results.Count == 1
            ? results[0].Message
            : Summarise(results);
    }

    private bool CanAddExtension => !string.IsNullOrWhiteSpace(ExtensionText);

    [RelayCommand(CanExecute = nameof(CanAddExtension))]
    private void AddExtension()
    {
        var added = new List<ExclusionChangeResult>();
        foreach (var part in ExtensionText.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            added.Add(_editor.Add(ExclusionKind.Extension, part, NewRuleMode, "Uzantı"));
        }

        var invalid = added.Where(r => r.Change == ExclusionChange.Invalid).ToList();
        ExtensionError = invalid.Count == 0 ? null : $"Geçersiz uzantı: örneğin .psd veya .tar.gz yaz. ({string.Join(", ", invalid.Select(r => r.Message))})";
        if (invalid.Count < added.Count)
        {
            ExtensionText = string.Empty;
            StatusMessage = added.Count == 1 ? added[0].Message : Summarise(added);
        }
    }

    private static string Summarise(IReadOnlyList<ExclusionChangeResult> results)
    {
        var added = results.Count(r => r.Succeeded);
        var present = results.Count(r => r.Change == ExclusionChange.AlreadyPresent);
        var failed = results.Count - added - present;
        var parts = new List<string> { $"{Format.Count(added)} kural eklendi" };
        if (present > 0)
        {
            parts.Add($"{Format.Count(present)} zaten vardı");
        }

        if (failed > 0)
        {
            parts.Add($"{Format.Count(failed)} eklenemedi");
        }

        return string.Join(", ", parts) + ".";
    }

    // ================================================================== editing

    internal async Task SetEnabledAsync(ExclusionRuleViewModel rule, bool enabled)
    {
        if (!enabled && rule.IsBuiltIn)
        {
            var choice = await _dialogs.ShowAsync(new MessageDialogViewModel
            {
                Title = "Korumayı kapat",
                Tone = DialogTone.Warning,
                Message = $"\"{rule.Name}\" koruması kapatılsın mı?",
                Bullets =
                [
                    "Bu konumdaki dosyalar büyük, eski veya kopya dosya olarak sonuçlarda seçilebilir hale gelir.",
                    "Seviye 3 öğeler yine de hiçbir zaman kendiliğinden seçilmez; her silmeden önce onay istenir.",
                    "Bu sayfadan istediğin an yeniden açabilirsin.",
                ],
                PrimaryText = "Korumayı kapat",
                SecondaryText = "Vazgeç",
            });
            if (choice != DialogChoice.Primary)
            {
                rule.Refresh(); // the switch springs back
                return;
            }
        }

        var saved = rule.IsBuiltIn
            ? _editor.SetBuiltIn(rule.Id, enabled: enabled)
            : _editor.UpdateUserRule(rule.Id, r => r with { IsEnabled = enabled });
        StatusMessage = saved
            ? $"\"{rule.Name}\" {(enabled ? "açıldı" : "kapatıldı")}."
            : "Ayarlar kaydedilemedi.";
        if (!saved)
        {
            rule.Refresh();
        }
    }

    internal void SetMode(ExclusionRuleViewModel rule, ExclusionMode mode)
    {
        var saved = rule.IsBuiltIn
            ? _editor.SetBuiltIn(rule.Id, mode: mode)
            : _editor.UpdateUserRule(rule.Id, r => r with { Mode = mode });
        StatusMessage = saved
            ? $"\"{rule.Name}\": {ExclusionEditor.DescribeMode(mode)}."
              + (mode == ExclusionMode.SkipScan ? " Bir sonraki taramada uygulanır." : string.Empty)
            : "Ayarlar kaydedilemedi.";
        if (!saved)
        {
            rule.Refresh();
        }
    }

    [RelayCommand]
    private void RemoveRule(ExclusionRuleViewModel? rule)
    {
        if (rule is null || rule.IsBuiltIn)
        {
            return;
        }

        _lastRemoved = _editor.RemoveUserRule(rule.Id);
        CanUndo = _lastRemoved is not null;
        StatusMessage = _lastRemoved is null ? "Ayarlar kaydedilemedi." : $"\"{rule.Name}\" kuralı kaldırıldı.";
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void UndoRemove()
    {
        if (_lastRemoved is { } removed && _editor.RestoreUserRule(removed.Rule, removed.Index))
        {
            StatusMessage = $"\"{ExclusionEditor.DisplayName(removed.Rule)}\" geri getirildi.";
        }

        _lastRemoved = null;
        CanUndo = false;
    }

    [RelayCommand]
    private async Task ResetBuiltInsAsync()
    {
        var choice = await _dialogs.ShowAsync(new MessageDialogViewModel
        {
            Title = "Yerleşik kuralları sıfırla",
            Tone = DialogTone.Info,
            Message = "Yerleşik kuralların hepsi varsayılan haline (açık, varsayılan mod) döner.",
            Bullets = ["Senin eklediğin kurallar değişmez."],
            PrimaryText = "Sıfırla",
            SecondaryText = "Vazgeç",
        });
        if (choice == DialogChoice.Primary)
        {
            StatusMessage = _editor.ResetBuiltIns() ? "Yerleşik kurallar varsayılana döndü." : "Ayarlar kaydedilemedi.";
        }
    }

    [RelayCommand]
    private void ShowInExplorer(ExclusionRuleViewModel? rule)
    {
        if (rule is { HasLocation: true })
        {
            _shell.ShowInExplorer(Environment.ExpandEnvironmentVariables(rule.Rule.Value));
        }
    }

    [RelayCommand]
    private void DismissStatus() => StatusMessage = null;
}
