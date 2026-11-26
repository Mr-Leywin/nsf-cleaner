using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NsfCleaner.UI.Services;

namespace NsfCleaner.UI.ViewModels.Dialogs;

/// <summary>
/// A question or notice with up to three buttons. With <see cref="AcknowledgementText"/> the
/// main button stays disabled until the user ticks the box (used before permanent deletion).
/// </summary>
public sealed partial class MessageDialogViewModel : DialogViewModel
{
    public required string Message { get; init; }

    /// <summary>Short facts listed under the message.</summary>
    public IReadOnlyList<string> Bullets { get; init; } = [];

    public required string PrimaryText { get; init; }

    public string? SecondaryText { get; init; }

    public string? TertiaryText { get; init; }

    /// <summary>Checkbox text the user must tick before the main button works.</summary>
    public string? AcknowledgementText { get; init; }

    public bool HasBullets => Bullets.Count > 0;

    public bool HasSecondary => SecondaryText is not null;

    public bool HasTertiary => TertiaryText is not null;

    public bool HasAcknowledgement => AcknowledgementText is not null;

    /// <summary>The main button deletes something irreversibly (drawn red).</summary>
    public bool IsDestructive => Tone == DialogTone.Danger;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrimaryCommand))]
    public partial bool IsAcknowledged { get; set; }

    private bool CanPrimary => AcknowledgementText is null || IsAcknowledged;

    [RelayCommand(CanExecute = nameof(CanPrimary))]
    private void Primary() => Close(DialogChoice.Primary);

    [RelayCommand]
    private void Secondary() => Close(DialogChoice.Secondary);

    [RelayCommand]
    private void Tertiary() => Close(DialogChoice.Tertiary);
}
