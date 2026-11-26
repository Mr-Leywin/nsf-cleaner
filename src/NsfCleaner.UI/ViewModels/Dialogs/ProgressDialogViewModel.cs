using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace NsfCleaner.UI.ViewModels.Dialogs;

/// <summary>Progress of a cleanup; the app closes it. "Durdur" asks the work to stop after the current item.</summary>
public sealed partial class ProgressDialogViewModel : DialogViewModel
{
    private readonly CancellationTokenSource _stop = new();

    public override bool CanCancel => false;

    public CancellationToken StopToken => _stop.Token;

    [ObservableProperty]
    public partial string Message { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Detail { get; set; } = string.Empty;

    /// <summary>0..1, or <c>null</c> while the amount of work is unknown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIndeterminate), nameof(Percent))]
    public partial double? Fraction { get; set; }

    [ObservableProperty]
    public partial bool IsStopping { get; set; }

    public bool IsIndeterminate => Fraction is null;

    public double Percent => (Fraction ?? 0) * 100;

    public bool CanStop { get; init; } = true;

    [RelayCommand]
    private void Stop()
    {
        if (CanStop && !IsStopping)
        {
            IsStopping = true;
            Message = "Durduruluyor… (şu anki öğe bitince)";
            _stop.Cancel();
        }
    }
}
