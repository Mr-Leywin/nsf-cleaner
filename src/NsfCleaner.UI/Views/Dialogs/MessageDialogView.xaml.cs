using System.Windows.Controls;
using NsfCleaner.UI.ViewModels.Dialogs;

namespace NsfCleaner.UI.Views.Dialogs;

public partial class MessageDialogView : UserControl
{
    public MessageDialogView()
    {
        InitializeComponent();

        // Destructive dialogs start on "Vazgeç"; others on the main button.
        DialogFocus.Attach(this, dialog =>
            dialog is MessageDialogViewModel { IsDestructive: true } ? SecondaryButton : PrimaryButton);
    }
}
