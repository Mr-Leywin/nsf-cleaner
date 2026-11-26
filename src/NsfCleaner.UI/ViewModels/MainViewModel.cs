using System.ComponentModel;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using NsfCleaner.UI.Services;

namespace NsfCleaner.UI.ViewModels;

/// <summary>Shell view-model: sidebar pages, the current page and status information.</summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly INavigationService _navigation;

    public MainViewModel(
        INavigationService navigation,
        IEnumerable<PageViewModel> pages,
        IElevationService elevation,
        DialogHost dialogs)
    {
        _navigation = navigation;
        Dialogs = dialogs;
        Pages = [.. pages];
        ElevationText = elevation.IsElevated ? "Yönetici modu" : "Standart kullanıcı";
        VersionText = "Sürüm " + GetDisplayVersion();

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

    public string ElevationText { get; }

    public string VersionText { get; }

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
