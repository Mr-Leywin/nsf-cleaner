using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using NsfCleaner.Core.Models;

namespace NsfCleaner.UI.Converters;

/// <summary>
/// Maps a <see cref="RiskLevel"/> to its theme brush (<c>Brush.Risk.{Level}{Suffix}</c>),
/// so risk colours are only ever defined by the theme (Nightshift.Design.Wpf).
/// </summary>
[ValueConversion(typeof(RiskLevel), typeof(Brush))]
public sealed class RiskLevelToBrushConverter : IValueConverter
{
    /// <summary>Optional key suffix, e.g. <c>.Tint</c> for the translucent badge background.</summary>
    public string Suffix { get; set; } = string.Empty;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is RiskLevel level
            && Application.Current?.TryFindResource($"Brush.Risk.{level}{Suffix}") is Brush brush)
        {
            return brush;
        }

        return Brushes.Transparent;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
