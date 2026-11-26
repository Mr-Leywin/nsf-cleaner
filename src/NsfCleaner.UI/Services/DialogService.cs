using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using NsfCleaner.UI.ViewModels.Dialogs;

namespace NsfCleaner.UI.Services;

/// <summary>Which button closed a dialog.</summary>
public enum DialogChoice
{
    /// <summary>Closed without a choice (Esc, or closed by the app).</summary>
    None,
    Primary,
    Secondary,
    Tertiary,
}

/// <summary>
/// Shows dialogs inside the main window (a dark overlay above the page), so they look like the
/// rest of the app and keep keyboard focus. View-models only see this interface.
/// </summary>
public interface IDialogService
{
    /// <summary>Shows the dialog and completes when the user closes it.</summary>
    Task<DialogChoice> ShowAsync(DialogViewModel dialog);

    /// <summary>Shows a dialog that the caller closes itself (progress).</summary>
    void Show(DialogViewModel dialog);

    void Close(DialogViewModel dialog);

    /// <summary>The Windows folder picker; <c>null</c> when cancelled.</summary>
    string? PickFolder(string title);

    /// <summary>The Windows folder picker with multiple selection; empty when cancelled.</summary>
    IReadOnlyList<string> PickFolders(string title);

    /// <summary>The Windows file picker with multiple selection; empty when cancelled.</summary>
    IReadOnlyList<string> PickFiles(string title);
}

/// <summary>
/// The overlay host: <see cref="Current"/> is the dialog on top. Dialogs opened while another
/// is open stack above it and return to it when closed.
/// </summary>
public sealed partial class DialogHost : ObservableObject, IDialogService
{
    private readonly ObservableCollection<DialogViewModel> _open = [];

    public DialogViewModel? Current => _open.Count == 0 ? null : _open[^1];

    public bool HasDialog => _open.Count > 0;

    public Task<DialogChoice> ShowAsync(DialogViewModel dialog)
    {
        Show(dialog);
        return dialog.Completion;
    }

    public void Show(DialogViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        if (_open.Contains(dialog))
        {
            return;
        }

        dialog.Closed += OnClosed;
        _open.Add(dialog);
        Notify();
    }

    public void Close(DialogViewModel dialog) => dialog.Close(DialogChoice.None);

    public string? PickFolder(string title)
    {
        var picker = new Microsoft.Win32.OpenFolderDialog { Title = title, Multiselect = false };
        return picker.ShowDialog(System.Windows.Application.Current?.MainWindow) == true ? picker.FolderName : null;
    }

    public IReadOnlyList<string> PickFolders(string title)
    {
        var picker = new Microsoft.Win32.OpenFolderDialog { Title = title, Multiselect = true };
        return picker.ShowDialog(System.Windows.Application.Current?.MainWindow) == true ? picker.FolderNames : [];
    }

    public IReadOnlyList<string> PickFiles(string title)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Title = title, Multiselect = true, CheckFileExists = true };
        return picker.ShowDialog(System.Windows.Application.Current?.MainWindow) == true ? picker.FileNames : [];
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (sender is DialogViewModel dialog)
        {
            dialog.Closed -= OnClosed;
            _open.Remove(dialog);
            Notify();
        }
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(HasDialog));
    }
}
