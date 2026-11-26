using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace NsfCleaner.UI.Views;

public partial class ResultsView : UserControl
{
    /// <summary>From this width the details pane and every list column have their full size.</summary>
    private const double WideWidth = 1000;

    /// <summary>
    /// Between this and <see cref="WideWidth"/> (a 1280 px window) the details pane stays, a little
    /// narrower, and the list drops its age column (the date is in the details pane) so names keep
    /// their room. Below it the details pane gives all its room to the list.
    /// </summary>
    private const double CompactWidth = 860;

    public ResultsView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => Arrange(e.NewSize.Width);
    }

    private void Arrange(double width)
    {
        var details = width >= WideWidth ? 320 : width >= CompactWidth ? 280 : 0;
        DetailsPane.Visibility = details > 0 ? Visibility.Visible : Visibility.Collapsed;
        DetailsGap.Width = new GridLength(details > 0 ? 16 : 0);
        DetailsColumn.Width = new GridLength(details);

        var wide = width >= WideWidth;
        Resources["Col.Reason"] = new GridLength(wide ? 220 : 176);
        Resources["Col.Date"] = new GridLength(wide ? 92 : 0);
    }

    /// <summary>Opens a drop-down button's menu under it on a left click.</summary>
    private void OnDropDownClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }
}
