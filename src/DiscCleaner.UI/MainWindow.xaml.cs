using System.Windows;
using System.Windows.Media;
using DiscCleaner.UI.Helpers;
using DiscCleaner.UI.ViewModels;

namespace DiscCleaner.UI;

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
