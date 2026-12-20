using System.ComponentModel;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NsfCleaner.UI.Services;
using NsfCleaner.UI.Services.Logging;

namespace NsfCleaner.UI.ViewModels;

/// <summary>Shell view-model: sidebar pages, the current page and status information.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly INavigationService _navigation;
    private readonly AdminRestartFlow _admin;
    private readonly LogHealth _log;

    public MainViewModel(
        INavigationService navigation,
        IEnumerable<PageViewModel> pages,
        IElevationService elevation,
        DialogHost dialogs,
        AdminRestartFlow admin,
        ScanWorkflow workflow,
        CleanupRunner runner,
        LogHealth log,
        UpdateService updates)
    {
        _navigation = navigation;
        _admin = admin;
        _log = log;
        Updates = updates;
        Dialogs = dialogs;
        Pages = [.. pages];
        IsElevated = elevation.IsElevated;
        VersionText = "Sürüm " + GetDisplayVersion();

        workflow.PropertyChanged += (_, _) => RestartElevatedCommand.NotifyCanExecuteChanged();
        runner.PropertyChanged += (_, _) => RestartElevatedCommand.NotifyCanExecuteChanged();
        _log.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasLogProblem));
            OnPropertyChanged(nameof(LogProblem));
        };
        _navigation.PropertyChanged += OnNavigationPropertyChanged;
        if (Pages.Count > 0)
        {
            _navigation.NavigateTo(Pages[0]);
        }
    }

    public IReadOnlyList<PageViewModel> Pages { get; }

    /// <summary>The in-window dialog layer.</summary>
    public DialogHost Dialogs { get; }

    public PageViewModel? CurrentPage
    {
        get => _navigation.CurrentPage;
        set
        {
            if (value is not null && !ReferenceEquals(value, _navigation.CurrentPage))
            {
                _navigation.NavigateTo(value);
            }
        }
    }

    public bool IsElevated { get; }

    public string WindowTitle => IsElevated ? "NSF Cleaner (Yönetici)" : "NSF Cleaner";

    public string ElevationText => IsElevated ? "Yönetici olarak çalışıyor" : "Standart kullanıcı";

    public string VersionText { get; }

    /// <summary>Why the last elevation attempt did not happen (declined in UAC, failed).</summary>
    [ObservableProperty]
    public partial string? ElevationMessage { get; private set; }

    /// <summary>The diagnostic log is not being written where it should be (shown in the sidebar).</summary>
    public bool HasLogProblem => _log.HasProblem;

    public string? LogProblem => _log.HasProblem ? _log.Problem : null;

    private bool CanRestartElevated => _admin.CanRestart;

    [RelayCommand(CanExecute = nameof(CanRestartElevated))]
    private async Task RestartElevatedAsync() => ElevationMessage = await _admin.RunAsync();

    /// <summary>Opens Ayarlar, where the log's file and the full reason are shown.</summary>
    [RelayCommand]
    private void ShowLogDetails() => _navigation.NavigateTo<SettingsViewModel>();

    /// <summary>A newer release (sidebar card) and the update actions.</summary>
    public UpdateService Updates { get; }

    /// <summary>Opens Ayarlar, where the update card is.</summary>
    [RelayCommand]
    private void ShowUpdateDetails() => _navigation.NavigateTo<SettingsViewModel>();

    private void OnNavigationPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(INavigationService.CurrentPage))
        {
            OnPropertyChanged(nameof(CurrentPage));
        }
    }

    private static string GetDisplayVersion()
    {
        var version = typeof(MainViewModel).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion ?? "0.0.0";

        // Drop the "+<commit hash>" suffix the SDK appends.
        var plus = version.IndexOf('+');
        return plus >= 0 ? version[..plus] : version;
    }
}
