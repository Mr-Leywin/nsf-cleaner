using System.Windows;
using System.Windows.Controls;
using NsfCleaner.UI.ViewModels;

namespace NsfCleaner.UI.Views;

public partial class AppearanceView : UserControl
{
    public AppearanceView() => InitializeComponent();

    /// <summary>Leaving a color code box shows the color in use, not half-typed or invalid text.</summary>
    private void OnHexLostFocus(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is TokenRowViewModel row)
        {
            row.RevertText();
        }
    }
}
