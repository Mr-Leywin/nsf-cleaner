using System.ComponentModel;
using System.IO;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NsfCleaner.Core.Config;
using NsfCleaner.UI.Services;
using NsfCleaner.UI.Services.Logging;
using NsfCleaner.UI.ViewModels.Dialogs;
using NsfCleaner.UI.ViewModels.Settings;

namespace NsfCleaner.UI.ViewModels;

/// <summary>
/// Thresholds, deletion behaviour, folders and administrator rights. Every valid change is
/// saved immediately; "Varsayılanlara sıfırla" never touches the exclusion list.
/// </summary>
public sealed partial class SettingsViewModel : PageViewModel
{
    private readonly SettingsService _settings;
    private readonly AppPaths _paths;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly AdminRestartFlow _admin;
    private readonly LogHealth _log;
    private bool _loading;

    public SettingsViewModel(
        SettingsService settings,
        AppPaths paths,
        IDialogService dialogs,
        IShellService shell,
        IElevationService elevation,
        AdminRestartFlow admin,
        ScanWorkflow workflow,
        CleanupRunner runner,
        LogHealth log,
        UpdateService updates)
    {
        Updates = updates;
        _settings = settings;
        _paths = paths;
        _dialogs = dialogs;
        _shell = shell;
        _admin = admin;
        _log = log;
        IsElevated = elevation.IsElevated;
        _log.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(LogFile));
            OnPropertyChanged(nameof(LogStatus));
            OnPropertyChanged(nameof(HasLogProblem));
            OnPropertyChanged(nameof(LogDetail));
        };

        Fields =
        [
            Field("Büyük dosya sınırı", "Bu boyuttan büyük dosyalar Seviye 3'te \"Büyük dosyalar\" olarak listelenir.", "MB",
                SettingsValidator.MegabytesRange, s => s.LargeFileThresholdMb, (s, v) => s with { LargeFileThresholdMb = v }),
            Field("Kullanılmayan dosya süresi", "Bu kadar gündür açılmamış ve değiştirilmemiş dosyalar \"Uzun süredir kullanılmayan\" olarak listelenir.", "gün",
                SettingsValidator.DaysRange, s => s.StaleFileAgeDays, (s, v) => s with { StaleFileAgeDays = v }),
            Field("Kullanılmayan dosya alt sınırı", "Bundan küçük kullanılmayan dosyalar listelenmez (az yer kaplarlar ve sayıları çok fazladır).", "MB",
                SettingsValidator.MegabytesRange, s => s.StaleFileMinSizeMb, (s, v) => s with { StaleFileMinSizeMb = v }),
            Field("Eski indirme süresi", "İndirilenler'de bu kadar gündür duran kurulum dosyaları ve arşivler listelenir.", "gün",
                SettingsValidator.DaysRange, s => s.OldDownloadAgeDays, (s, v) => s with { OldDownloadAgeDays = v }),
            Field("Eski günlük dosyası süresi", "Bundan eski .log dosyaları Seviye 1'de güvenle silinebilir olarak önerilir.", "gün",
                SettingsValidator.DaysRange, s => s.OldLogAgeDays, (s, v) => s with { OldLogAgeDays = v }),
            Field("Hareketsiz proje süresi", "Bu kadar gündür değişmeyen projelerin derleme çıktıları (bin, obj, node_modules…) önerilir.", "gün",
                SettingsValidator.DaysRange, s => s.InactiveProjectAgeDays, (s, v) => s with { InactiveProjectAgeDays = v }),
            Field("Kopya taraması alt sınırı", "Bundan küçük dosyalar kopya karşılaştırmasına katılmaz (tarama daha hızlı biter).", "KB",
                SettingsValidator.DuplicateKilobytesRange, s => s.DuplicateMinSizeKb, (s, v) => s with { DuplicateMinSizeKb = v }),
        ];

        if (settings.LoadResult.WasReset)
        {
            LoadNotice = $"Ayar dosyası okunamadığı için varsayılanlar yüklendi. Eski dosya yedeklendi: {settings.LoadResult.CorruptFileBackupPath}";
        }
        else if (settings.LoadResult.Issues.Count > 0)
        {
            LoadNotice = $"Ayar dosyasındaki {settings.LoadResult.Issues.Count} değer geçersizdi ve düzeltildi.";
        }

        workflow.PropertyChanged += OnBusyChanged;
        runner.PropertyChanged += OnBusyChanged;
        _settings.Changed += (_, _) => Load();
        Load();
    }

    public override string Title => "Ayarlar";

    public override string Description => "Eşik değerleri, silme davranışı, klasörler ve yönetici izni.";

    public override string IconGlyph => "";

    public IReadOnlyList<SettingFieldViewModel> Fields { get; }

    /// <summary>The "Güncellemeler" card.</summary>
    public UpdateService Updates { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRecycleDefault), nameof(IsPermanentDefault))]
    public partial DeleteMode DefaultMode { get; private set; }

    public bool IsRecycleDefault
    {
        get => DefaultMode == DeleteMode.RecycleBin;
        set
        {
            if (value)
            {
                Save(s => s with { Cleanup = s.Cleanup with { DefaultMode = DeleteMode.RecycleBin } });
            }
        }
    }

    public bool IsPermanentDefault
    {
        get => DefaultMode == DeleteMode.Permanent;
        set
        {
            if (value)
            {
                Save(s => s with { Cleanup = s.Cleanup with { DefaultMode = DeleteMode.Permanent } });
            }
        }
    }

    [ObservableProperty]
    public partial bool DeleteCachesPermanently { get; private set; }

    /// <summary>Bound to the switch: turning it on asks first.</summary>
    public bool DeleteCachesPermanentlySwitch
    {
        get => DeleteCachesPermanently;
        set
        {
            if (value != DeleteCachesPermanently)
            {
                _ = SetDeleteCachesPermanentlyAsync(value);
            }
        }
    }

    [ObservableProperty]
    public partial string? StatusMessage { get; set; }

    /// <summary>Shown when the settings file had to be repaired or reset at start.</summary>
    public string? LoadNotice { get; }

    public bool IsElevated { get; }

    public string ElevationTitle => IsElevated ? "Yönetici olarak çalışıyor" : "Standart kullanıcı olarak çalışıyor";

    public string ElevationText => IsElevated
        ? "Windows klasörleri ve standart kullanıcıya kapalı konumlar da taranabilir. Koruma kuralları yönetici modunda da aynen geçerlidir."
        : "Çoğu temizlik için yeterli. Windows'un geçici dosyaları, hata raporları ve bazı sistem klasörleri yalnızca yönetici olarak taranabilir.";

    public bool CanRestartElevated => _admin.CanRestart;

    public string SettingsFile => _paths.SettingsFile;

    public string DataFolder => _paths.RootDirectory;

    /// <summary>The file the diagnostic log is written to right now.</summary>
    public string LogFile => _log.FilePath ?? Path.Combine(_paths.LogDirectory, "nsfcleaner-yyyyMMdd.log");

    public bool HasLogProblem => _log.HasProblem;

    public string LogStatus => _log.State switch
    {
        LogHealthState.Ok => "Günlük yazılıyor.",
        LogHealthState.Fallback => _log.Problem ?? "Günlük yedek konuma yazılıyor.",
        LogHealthState.Failed => _log.Problem ?? "Günlük yazılamıyor.",
        _ => "Günlük bu oturumda kullanılmıyor.",
    };

    /// <summary>The underlying errors, for a bug report.</summary>
    public string? LogDetail => _log.HasProblem ? _log.Detail : null;

    public string VersionText => $"NSF Cleaner {Version()} · MIT lisansı";

    public string CopyrightText =>
        typeof(SettingsViewModel).Assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? string.Empty;

    private SettingFieldViewModel Field(
        string label,
        string description,
        string unit,
        (int Min, int Max) range,
        Func<ScanSettings, int> get,
        Func<ScanSettings, int, ScanSettings> set) =>
        new(label, description, unit, range, get, set, change =>
        {
            if (!_loading)
            {
                Save(s => s with { Scan = change(s.Scan) }, "Kaydedildi. Yeni eşik bir sonraki taramada kullanılır.");
            }
        });

    private void Load()
    {
        _loading = true;
        var current = _settings.Current;
        foreach (var field in Fields)
        {
            // Keep what the user is typing when the change came from that field.
            if (!field.HasError)
            {
                field.Load(current.Scan);
            }
        }

        DefaultMode = current.Cleanup.DefaultMode;
        DeleteCachesPermanently = current.Cleanup.DeleteCachesPermanently;
        OnPropertyChanged(nameof(DeleteCachesPermanentlySwitch));
        _loading = false;
    }

    private bool Save(Func<AppSettings, AppSettings> change, string? message = "Kaydedildi.")
    {
        try
        {
            _settings.Update(change);
            StatusMessage = message;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = $"Ayarlar kaydedilemedi: {ex.Message}";
            Load();
            return false;
        }
    }

    private async Task SetDeleteCachesPermanentlyAsync(bool enable)
    {
        if (enable)
        {
            var choice = await _dialogs.ShowAsync(new MessageDialogViewModel
            {
                Title = "Önbellekleri doğrudan sil",
                Tone = DialogTone.Warning,
                Message = "Seviye 1-2 öğeler (geçici dosyalar, önbellekler, eski derleme çıktıları) Geri Dönüşüm Kutusuna gitmeden, kalıcı olarak silinecek.",
                Bullets =
                [
                    "Alan hemen açılır; bu öğeler kendiliğinden yeniden oluşturulduğu için genellikle geri almaya gerek olmaz.",
                    "Seviye 3 öğeler (büyük, eski, kopya dosyalar) yine Geri Dönüşüm Kutusuna gider.",
                    "Her temizlikten önce kalıcı silme onayı istenmeye devam eder.",
                ],
                PrimaryText = "Aç",
                SecondaryText = "Vazgeç",
            });
            if (choice != DialogChoice.Primary)
            {
                OnPropertyChanged(nameof(DeleteCachesPermanentlySwitch)); // the switch springs back
                return;
            }
        }

        Save(s => s with { Cleanup = s.Cleanup with { DeleteCachesPermanently = enable } });
    }

    [RelayCommand]
    private async Task ResetToDefaultsAsync()
    {
        var choice = await _dialogs.ShowAsync(new MessageDialogViewModel
        {
            Title = "Varsayılanlara sıfırla",
            Tone = DialogTone.Info,
            Message = "Eşik değerleri ve silme seçenekleri ilk kurulumdaki haline döner.",
            Bullets = ["İstisna listen (yerleşik kural değişiklikleri ve kendi kuralların) olduğu gibi kalır.", "Geçmiş kayıtları silinmez."],
            PrimaryText = "Sıfırla",
            SecondaryText = "Vazgeç",
        });
        if (choice != DialogChoice.Primary)
        {
            return;
        }

        foreach (var field in Fields.Where(f => f.HasError))
        {
            field.Load(new ScanSettings()); // drop half-typed values
        }

        Save(s => s with { Scan = new ScanSettings(), Cleanup = new CleanupSettings() }, "Eşikler ve silme seçenekleri varsayılana döndü.");
    }

    [RelayCommand]
    private void OpenDataFolder() => OpenFolder(_paths.RootDirectory);

    /// <summary>Opens the folder the log is actually written to (a fallback folder when there is one).</summary>
    [RelayCommand]
    private void OpenLogFolder() => OpenFolder(Path.GetDirectoryName(_log.FilePath) ?? _paths.LogDirectory);

    [RelayCommand]
    private void OpenHistoryFolder() => OpenFolder(_paths.HistoryDirectory);

    [RelayCommand(CanExecute = nameof(CanRestartElevated))]
    private async Task RestartElevatedAsync() => StatusMessage = await _admin.RunAsync();

    [RelayCommand]
    private void DismissStatus() => StatusMessage = null;

    private void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = $"Klasör açılamadı: {ex.Message}";
            return;
        }

        _shell.OpenFolder(folder);
    }

    private void OnBusyChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(CanRestartElevated));
        RestartElevatedCommand.NotifyCanExecuteChanged();
    }

    private static string Version()
    {
        var version = typeof(SettingsViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        var plus = version.IndexOf('+');
        return plus >= 0 ? version[..plus] : version;
    }
}
