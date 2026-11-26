using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using NsfCleaner.UI.ViewModels.Dialogs;

namespace NsfCleaner.UI.Views.Dialogs;

/// <summary>Puts keyboard focus inside a dialog whenever one opens.</summary>
internal static class DialogFocus
{
    /// <summary>
    /// Focuses <paramref name="preferred"/> when it can take focus, otherwise the first focusable
    /// element. Destructive dialogs focus the safe button, so Enter never deletes by accident.
    /// Runs on load and whenever the view is reused for the next dialog of the same type.
    /// </summary>
    public static void Attach(UserControl view, Func<DialogViewModel, Control?> preferred)
    {
        void Focus() => view.Dispatcher.BeginInvoke(() =>
        {
            if (view.DataContext is DialogViewModel dialog && preferred(dialog) is { IsVisible: true, IsEnabled: true } target)
            {
                Keyboard.Focus(target);
                return;
            }

            view.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }, DispatcherPriority.Input);

        view.Loaded += (_, _) => Focus();
        view.DataContextChanged += (_, _) =>
        {
            if (view.IsLoaded)
            {
                Focus();
            }
        };
    }
}
