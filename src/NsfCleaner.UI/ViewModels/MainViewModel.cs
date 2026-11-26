using System.ComponentModel;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NsfCleaner.UI.Services;

namespace NsfCleaner.UI.ViewModels;

/// <summary>Shell view-model: sidebar pages, the current page and status information.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly INavigationService _navigation;
    private readonly AdminRestartFlow _admin;

    public MainViewModel(
        INavigationService navigation,
        IEnumerable<PageViewModel> pages,
        IElevationService elevation,
        DialogHost dialogs,
        AdminRestartFlow admin,
        ScanWorkflow workflow,
        CleanupRunner runner)
    {
        _navigation = navigation;
        _admin = admin;
        Dialogs = dialogs;
        Pages = [.. pages];
        IsElevated = elevation.IsElevated;
        VersionText = "Sürüm " + GetDisplayVersion();

        workflow.PropertyChanged += (_, _) => RestartElevatedCommand.NotifyCanExecuteChanged();
        runner.PropertyChanged += (_, _) => RestartElevatedCommand.NotifyCanExecuteChanged();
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

    private bool CanRestartElevated => _admin.CanRestart;

    [RelayCommand(CanExecute = nameof(CanRestartElevated))]
    private async Task RestartElevatedAsync() => ElevationMessage = await _admin.RunAsync();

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
