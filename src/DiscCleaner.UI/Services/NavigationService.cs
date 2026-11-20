using CommunityToolkit.Mvvm.ComponentModel;
using DiscCleaner.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace DiscCleaner.UI.Services;

/// <inheritdoc cref="INavigationService" />
public sealed partial class NavigationService(IServiceProvider services) : ObservableObject, INavigationService
{
    [ObservableProperty]
    public partial PageViewModel? CurrentPage { get; private set; }

    public void NavigateTo(PageViewModel page)
    {
        ArgumentNullException.ThrowIfNull(page);
        CurrentPage = page;
    }

    public void NavigateTo<TPage>()
        where TPage : PageViewModel =>
        NavigateTo(services.GetRequiredService<TPage>());
}
