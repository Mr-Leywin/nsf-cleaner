using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NsfCleaner.UI.ViewModels;

namespace NsfCleaner.UI.Views;

/// <summary>Turns folders and files dropped from Explorer into exclusion rules.</summary>
public partial class ExclusionsView : UserControl
{
    public ExclusionsView() => InitializeComponent();

    private static bool HasFiles(DragEventArgs e) => e.Data.GetDataPresent(DataFormats.FileDrop);

    private void OnDragEnter(object sender, DragEventArgs e)
    {
        if (HasFiles(e))
        {
            DropTarget.BorderBrush = (Brush)FindResource("Brush.Accent");
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = HasFiles(e) ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e) =>
        DropTarget.BorderBrush = (Brush)FindResource("Brush.BorderStrong");

    private void OnDrop(object sender, DragEventArgs e)
    {
        DropTarget.BorderBrush = (Brush)FindResource("Brush.BorderStrong");
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths && DataContext is ExclusionsViewModel viewModel)
        {
            viewModel.AddPaths(paths);
        }
    }
}
