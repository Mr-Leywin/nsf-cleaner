using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace NsfCleaner.UI.ViewModels.Dialogs;

/// <summary>
/// Progress of a cleanup; the app closes it. "Durdur" asks the work to stop: it ends at the next
/// file (inside a folder or a Recycle Bin too), and what was done until then is reported.
/// </summary>
public sealed partial class ProgressDialogViewModel : DialogViewModel
{
    private readonly CancellationTokenSource _stop = new();

    public override bool CanCancel => false;

    public CancellationToken StopToken => _stop.Token;

    /// <summary>What is happening, e.g. "C: Geri Dönüşüm Kutusu boşaltılıyor".</summary>
    [ObservableProperty]
    public partial string Message { get; set; } = string.Empty;

    /// <summary>Where: the path of the item being worked on.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrentPath))]
    public partial string? CurrentPath { get; set; }

    /// <summary>Inside the current item: "12.345 dosya · 3,2 GB / 10,4 GB".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasItemDetail))]
    public partial string? ItemDetail { get; set; }

    /// <summary>The run as a whole: "3 / 45 öğe · 1,2 GB".</summary>
    [ObservableProperty]
    public partial string Detail { get; set; } = string.Empty;

    /// <summary>0..1, or <c>null</c> while the amount of work is unknown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIndeterminate), nameof(Percent))]
    public partial double? Fraction { get; set; }

    [ObservableProperty]
    public partial bool IsStopping { get; set; }

    public bool HasCurrentPath => !string.IsNullOrEmpty(CurrentPath);

    public bool HasItemDetail => !string.IsNullOrEmpty(ItemDetail);

    public bool IsIndeterminate => Fraction is null;

    public double Percent => (Fraction ?? 0) * 100;

    public bool CanStop { get; init; } = true;

    /// <summary>Shown once "Durdur" is pressed.</summary>
    public string StopMessage { get; init; } = "Durduruluyor… Şu anki dosya bitince durur; yapılanlar rapora yazılır.";

    [RelayCommand]
    private void Stop()
    {
        if (CanStop && !IsStopping)
        {
            IsStopping = true;
            Message = StopMessage;
            _stop.Cancel();
        }
    }
}
