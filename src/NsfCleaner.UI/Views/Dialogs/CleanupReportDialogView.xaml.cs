using System.Windows.Controls;

namespace NsfCleaner.UI.Views.Dialogs;

public partial class CleanupReportDialogView : UserControl
{
    public CleanupReportDialogView()
    {
        InitializeComponent();
        DialogFocus.Attach(this, _ => PrimaryButton);
    }
}
