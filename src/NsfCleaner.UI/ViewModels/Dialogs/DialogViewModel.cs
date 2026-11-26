using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NsfCleaner.UI.Services;

namespace NsfCleaner.UI.ViewModels.Dialogs;

/// <summary>Visual weight of a dialog: the icon and the colour of its main button.</summary>
public enum DialogTone
{
    Info,
    Warning,
    Danger,
    Success,
}

/// <summary>Base of every in-window dialog.</summary>
public abstract partial class DialogViewModel : ObservableObject
{
    private readonly TaskCompletionSource<DialogChoice> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public event EventHandler? Closed;

    public required string Title { get; init; }

    public DialogTone Tone { get; init; } = DialogTone.Info;

    /// <summary>Esc (and the host) may close it without a choice.</summary>
    public virtual bool CanCancel => true;

    public bool IsOpen => !_completion.Task.IsCompleted;

    public Task<DialogChoice> Completion => _completion.Task;

    public DialogChoice Choice => _completion.Task.IsCompleted ? _completion.Task.Result : DialogChoice.None;

    public void Close(DialogChoice choice)
    {
        if (_completion.TrySetResult(choice))
        {
            OnPropertyChanged(nameof(IsOpen));
            Closed?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => Close(DialogChoice.None);
}
