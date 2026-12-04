using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace Nightshift.Design.Wpf;

/// <summary>
/// Color math shared with the web library (src/theme.js). Colors are strings: "#rrggbb" or "#rrggbbaa".
/// The same rounding rules as the JavaScript version are used on purpose: a custom theme built here must map to
/// exactly the same brushes as a preset with the same tokens (the smoke test compares all presets).
/// </summary>
public static class NsColor
{
    private static readonly Regex Func = new(@"^rgba?\(\s*(.+?)\s*\)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Hex = new(@"^#?([0-9a-f]{3}|[0-9a-f]{6}|[0-9a-f]{8})$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Numbers = new(@"^(\d{1,3})\s*[,\s]\s*(\d{1,3})\s*[,\s]\s*(\d{1,3})(?:\s*[,\s]\s*(\d*\.?\d+%?))?$", RegexOptions.Compiled);

    /// <summary>
    /// Parses "#rgb", "#rrggbb", "#rrggbbaa", "rrggbb", "r,g,b", "rgb(r g b)" and "rgba(r, g, b, a)".
    /// Returns [r, g, b] or [r, g, b, a] (a in 0..1), or null.
    /// </summary>
    public static double[]? Parse(string? input)
    {
        if (input is null) return null;
        var s = input.Trim();
        var fn = Func.Match(s);
        if (fn.Success) s = fn.Groups[1].Value.Replace("/", ",");

        var m = Hex.Match(s);
        if (m.Success)
        {
            var h = m.Groups[1].Value;
            if (h.Length == 3) h = string.Concat(h[0], h[0], h[1], h[1], h[2], h[2]);
            var rgb = new double[] { Convert.ToInt32(h[..2], 16), Convert.ToInt32(h.Substring(2, 2), 16), Convert.ToInt32(h.Substring(4, 2), 16) };
            return h.Length == 8 ? [rgb[0], rgb[1], rgb[2], Convert.ToInt32(h.Substring(6, 2), 16) / 255.0] : rgb;
        }

        var n = Numbers.Match(s);
        if (n.Success)
        {
            var rgb = new double[3];
            for (var i = 0; i < 3; i++)
            {
                rgb[i] = double.Parse(n.Groups[i + 1].Value, CultureInfo.InvariantCulture);
                if (rgb[i] > 255) return null;
            }

            if (!n.Groups[4].Success) return rgb;
            var t = n.Groups[4].Value;
            var a = t.EndsWith('%') ? double.Parse(t[..^1], CultureInfo.InvariantCulture) / 100 : double.Parse(t, CultureInfo.InvariantCulture);
            return a is >= 0 and <= 1 ? [rgb[0], rgb[1], rgb[2], a] : null;
        }

        return null;
    }

    /// <summary>Normalizes any accepted notation to lowercase "#rrggbb" or "#rrggbbaa", or null when it is not a color.</summary>
    public static string? Normalize(string? input)
    {
        var c = Parse(input);
        return c is null ? null : ToHex(c);
    }

    private static int Byte(double n) => (int)Math.Round(Math.Clamp(n, 0, 255), MidpointRounding.AwayFromZero);

    internal static string ToHex(double[] c)
    {
        var s = "#" + Byte(c[0]).ToString("x2", CultureInfo.InvariantCulture) + Byte(c[1]).ToString("x2", CultureInfo.InvariantCulture) + Byte(c[2]).ToString("x2", CultureInfo.InvariantCulture);
        return c.Length > 3 && c[3] < 1 ? s + Byte(c[3] * 255).ToString("x2", CultureInfo.InvariantCulture) : s;
    }

    private static double[] Must(string color) => Parse(color) ?? throw new ArgumentException($"Not a color: '{color}'.", nameof(color));

    public static string Mix(string a, string b, double t)
    {
        double[] pa = Must(a), pb = Must(b);
        return ToHex([pa[0] + (pb[0] - pa[0]) * t, pa[1] + (pb[1] - pa[1]) * t, pa[2] + (pb[2] - pa[2]) * t]);
    }

    /// <summary>Composites a possibly translucent color over an opaque background.</summary>
    public static string Flatten(string color, string over)
    {
        double[] c = Must(color), o = Must(over);
        var a = c.Length > 3 ? c[3] : 1;
        return ToHex([c[0] * a + o[0] * (1 - a), c[1] * a + o[1] * (1 - a), c[2] * a + o[2] * (1 - a)]);
    }

    public static double Luminance(string color)
    {
        var p = Must(color);
        double L(double v)
        {
            v /= 255;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * L(p[0]) + 0.7152 * L(p[1]) + 0.0722 * L(p[2]);
    }

    public static double Contrast(string a, string b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    /// <summary>"#AARRGGBB", the notation WPF resources use.</summary>
    internal static string Hex8(string color)
    {
        var p = Must(color);
        var a = Byte((p.Length > 3 ? p[3] : 1) * 255);
        return "#" + a.ToString("X2", CultureInfo.InvariantCulture) + Byte(p[0]).ToString("X2", CultureInfo.InvariantCulture) + Byte(p[1]).ToString("X2", CultureInfo.InvariantCulture) + Byte(p[2]).ToString("X2", CultureInfo.InvariantCulture);
    }

    internal static string Hex6(string color)
    {
        var p = Must(color);
        return "#" + Byte(p[0]).ToString("X2", CultureInfo.InvariantCulture) + Byte(p[1]).ToString("X2", CultureInfo.InvariantCulture) + Byte(p[2]).ToString("X2", CultureInfo.InvariantCulture);
    }

    /// <summary>Multiplies any alpha the color already has (shadcn writes e.g. bg-input/30 on a token that is itself translucent).</summary>
    internal static string WithAlpha(string color, double alpha)
    {
        var p = Must(color);
        var al = Byte((p.Length > 3 ? p[3] : 1) * alpha * 255);
        return Hex8(Hex6(color) + al.ToString("x2", CultureInfo.InvariantCulture));
    }

    /// <summary>A WPF color from "#rrggbb", "#rrggbbaa" or "#AARRGGBB" produced by this library.</summary>
    public static Color ToColor(string color)
    {
        var p = Must(color);
        return Color.FromArgb((byte)Byte((p.Length > 3 ? p[3] : 1) * 255), (byte)Byte(p[0]), (byte)Byte(p[1]), (byte)Byte(p[2]));
    }

    /// <summary>Normalized "#rrggbb" / "#rrggbbaa" for a WPF color.</summary>
    public static string FromColor(Color c) =>
        ToHex(c.A == 255 ? [c.R, c.G, c.B] : [c.R, c.G, c.B, c.A / 255.0]);

    /// <summary>"#AARRGGBB" (as stored in generated themes) to "#rrggbb" / "#rrggbbaa".</summary>
    internal static string FromHex8(string argb)
    {
        var h = argb.TrimStart('#');
        var a = Convert.ToInt32(h[..2], 16);
        var rgb = h[2..].ToLowerInvariant();
        return a == 255 ? "#" + rgb : "#" + rgb + a.ToString("x2", CultureInfo.InvariantCulture);
    }
}
