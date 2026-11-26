using System.Windows.Controls;

namespace NsfCleaner.UI.Views.Dialogs;

public partial class ProgressDialogView : UserControl
{
    public ProgressDialogView()
    {
        InitializeComponent();
        DialogFocus.Attach(this, _ => StopButton);
    }
}
