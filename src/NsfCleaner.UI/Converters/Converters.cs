using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using NsfCleaner.UI.ViewModels.Dialogs;

namespace NsfCleaner.UI.Converters;

/// <summary><c>true</c> → Visible; with <see cref="Invert"/>, <c>false</c> → Visible.</summary>
[ValueConversion(typeof(bool), typeof(Visibility))]
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        (value is true) ^ Invert ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        (value is Visibility.Visible) ^ Invert;
}

/// <summary>A value (non-empty for strings) → Visible; with <see cref="Invert"/>, nothing → Visible.</summary>
public sealed class HasValueToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var has = value is string text ? !string.IsNullOrEmpty(text) : value is not null;
        return has ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

[ValueConversion(typeof(bool), typeof(bool))]
public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
}

/// <summary>Row depth → left indentation.</summary>
[ValueConversion(typeof(int), typeof(Thickness))]
public sealed class DepthToIndentConverter : IValueConverter
{
    public double Step { get; set; } = 20;

    /// <summary>Depth that gets no indentation (1 in the results list, where level headers are 0).</summary>
    public int Offset { get; set; } = 1;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        new Thickness(value is int depth ? Math.Max(0, depth - Offset) * Step : 0, 0, 0, 0);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary><see cref="DialogTone"/> → theme brush (<c>Brush.Tone.{Tone}{Suffix}</c>).</summary>
public sealed class ToneToBrushConverter : IValueConverter
{
    public string Suffix { get; set; } = string.Empty;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is DialogTone tone && Application.Current?.TryFindResource($"Brush.Tone.{tone}{Suffix}") is Brush brush
            ? brush
            : Brushes.Transparent;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary><see cref="DialogTone"/> → icon glyph.</summary>
public sealed class ToneToGlyphConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        DialogTone.Warning => "",
        DialogTone.Danger => "",
        DialogTone.Success => "",
        _ => "",
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Disk fullness (0 normal, 1 getting full, 2 nearly full) → bar brush.</summary>
public sealed class FullnessToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var key = value switch
        {
            2 => "Brush.Risk.Protected",
            1 => "Brush.Risk.Review",
            _ => "Brush.Accent",
        };
        return Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Compares an enum value with the parameter (for radio-style toggles).</summary>
public sealed class EnumEqualsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is not null && parameter is not null && string.Equals(value.ToString(), parameter.ToString(), StringComparison.Ordinal);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true && parameter is string name ? Enum.Parse(targetType, name) : Binding.DoNothing;
}
