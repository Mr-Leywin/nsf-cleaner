using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using NsfCleaner.Core.Config;
using NsfCleaner.UI.Helpers;

namespace NsfCleaner.UI.ViewModels.Settings;

/// <summary>
/// A whole-number threshold. Valid input is saved as soon as it is typed; invalid input shows
/// what is allowed and is not saved.
/// </summary>
public sealed partial class SettingFieldViewModel : ObservableObject
{
    private readonly Func<ScanSettings, int> _get;
    private readonly Func<ScanSettings, int, ScanSettings> _set;
    private readonly Action<Func<ScanSettings, ScanSettings>> _save;
    private bool _loading;

    public SettingFieldViewModel(
        string label,
        string description,
        string unit,
        (int Min, int Max) range,
        Func<ScanSettings, int> get,
        Func<ScanSettings, int, ScanSettings> set,
        Action<Func<ScanSettings, ScanSettings>> save)
    {
        Label = label;
        Description = description;
        Unit = unit;
        Range = range;
        _get = get;
        _set = set;
        _save = save;
    }

    public string Label { get; }

    public string Description { get; }

    public string Unit { get; }

    public (int Min, int Max) Range { get; }

    public int Default => _get(new ScanSettings());

    public string DefaultText => $"Varsayılan: {Format.Count(Default)} {Unit}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => Error is not null;

    [ObservableProperty]
    public partial string Text { get; set; } = string.Empty;

    /// <summary>Read by screen readers for this list item.</summary>
    public override string ToString() => $"{Label}: {Text} {Unit}";

    /// <summary>Shows the value in effect (after loading or a reset).</summary>
    internal void Load(ScanSettings settings)
    {
        _loading = true;
        Text = _get(settings).ToString(CultureInfo.InvariantCulture);
        Error = null;
        _loading = false;
    }

    partial void OnTextChanged(string value)
    {
        if (_loading)
        {
            return;
        }

        var digits = value.Replace(".", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal).Trim();
        if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < Range.Min || number > Range.Max)
        {
            Error = $"{Format.Count(Range.Min)} ile {Format.Count(Range.Max)} arasında bir tam sayı gir.";
            return;
        }

        Error = null;
        _save(s => _set(s, number));
    }
}
