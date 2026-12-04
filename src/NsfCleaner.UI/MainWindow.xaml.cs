using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using NsfCleaner.Core.Deletion;
using NsfCleaner.UI.Helpers;
using NsfCleaner.UI.ViewModels;

namespace NsfCleaner.UI;

public partial class MainWindow : Window
{
    private readonly ShellRecycleBin _recycleBin;

    public MainWindow(MainViewModel viewModel, ShellRecycleBin recycleBin)
    {
        InitializeComponent();
        DataContext = viewModel;
        _recycleBin = recycleBin;
        FitToWorkArea();
    }

    /// <summary>Keeps the default size inside small screens (e.g. 1366×768 laptops).</summary>
    private void FitToWorkArea()
    {
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, Math.Max(MinWidth, area.Width * 0.95));
        Height = Math.Min(Height, Math.Max(MinHeight, area.Height * 0.95));
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyTitleBar();
        Nightshift.Design.Wpf.NsThemeManager.ThemeChanged += _ => ApplyTitleBar();

        // Any prompt Windows shows while recycling (e.g. "delete permanently?") belongs to this window.
        _recycleBin.OwnerWindow = new WindowInteropHelper(this).Handle;
    }

    /// <summary>Colours the native title bar like the current theme (dark caption for dark themes).</summary>
    private void ApplyTitleBar() =>
        DarkTitleBar.Apply(
            this,
            caption: (Color)FindResource("Color.Background"),
            border: (Color)FindResource("Color.Border"),
            dark: Nightshift.Design.Wpf.NsThemeManager.Current?.IsDark ?? true);
}
