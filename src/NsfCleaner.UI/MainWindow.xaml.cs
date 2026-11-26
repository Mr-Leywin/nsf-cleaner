using System.Windows;
using System.Windows.Media;
using NsfCleaner.UI.Helpers;
using NsfCleaner.UI.ViewModels;

namespace NsfCleaner.UI;

public partial class MainWindow : Window
{
    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        DarkTitleBar.Apply(
            this,
            caption: (Color)FindResource("Color.Background"),
            border: (Color)FindResource("Color.Border"));
    }
}
