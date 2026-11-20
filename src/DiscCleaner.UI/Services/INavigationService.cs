using System.ComponentModel;
using DiscCleaner.UI.ViewModels;

namespace DiscCleaner.UI.Services;

/// <summary>Tracks which page is shown in the main window and switches between pages.</summary>
public interface INavigationService : INotifyPropertyChanged
{
    PageViewModel? CurrentPage { get; }

    void NavigateTo(PageViewModel page);

    void NavigateTo<TPage>()
        where TPage : PageViewModel;
}
