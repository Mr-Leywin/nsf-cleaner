using System.Windows;
using System.Windows.Controls;

namespace NsfCleaner.UI.Views;

public partial class ResultsView : UserControl
{
    /// <summary>Below this width the details pane gives its room to the list.</summary>
    private const double DetailsMinimumWidth = 1000;

    public ResultsView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => ShowDetails(e.NewSize.Width >= DetailsMinimumWidth);
    }

    private void ShowDetails(bool show)
    {
        DetailsPane.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        DetailsGap.Width = new GridLength(show ? 16 : 0);
        DetailsColumn.Width = new GridLength(show ? 320 : 0);
    }
}
