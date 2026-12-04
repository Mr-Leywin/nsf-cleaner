using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Nightshift.Design.Wpf;

/// <summary>
/// A color swatch that opens a picker (saturation/brightness square, hue bar, opacity bar).
/// <see cref="ColorHex"/> is "#rrggbb" or "#rrggbbaa". <see cref="ColorPicked"/> fires only for changes the user makes in the picker.
/// </summary>
public sealed class NsColorPicker : Button
{
    private const double Width0 = 208, SvHeight = 140, BarHeight = 14;

    public static readonly DependencyProperty ColorHexProperty = DependencyProperty.Register(
        nameof(ColorHex), typeof(string), typeof(NsColorPicker), new FrameworkPropertyMetadata("#000000", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((NsColorPicker)d).OnColorHexChanged((string?)e.NewValue)));

    public string ColorHex { get => (string)GetValue(ColorHexProperty); set => SetValue(ColorHexProperty, value); }

    public event EventHandler<string>? ColorPicked;

    private readonly Border _chip = new() { CornerRadius = new CornerRadius(4), Width = 22, Height = 22 };
    private readonly Popup _popup = new() { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Bottom, PopupAnimation = PopupAnimation.Fade };
    private readonly GradientStop _hueStop = new(Colors.Red, 1);
    private readonly Canvas _svMarker = new() { Width = 0, Height = 0 };
    private readonly Canvas _hueMarker = new();
    private readonly Canvas _alphaMarker = new();
    private readonly GradientStop _alphaEnd = new(Colors.Black, 1);
    private readonly Border _preview = new() { Height = 18, CornerRadius = new CornerRadius(4) };
    private double _h, _s, _v = 1, _a = 1;
    private bool _internal;

    public NsColorPicker()
    {
        Width = 36; Height = 32; Padding = new Thickness(0);
        Cursor = Cursors.Hand;
        Focusable = true;
        SetResourceReference(StyleProperty, "Ns.Button.Outline");
        Content = _chip;
        _popup.PlacementTarget = this;
        _popup.Child = BuildPopup();
        Click += (_, _) => _popup.IsOpen = !_popup.IsOpen;
        OnColorHexChanged(ColorHex);
    }

    private static Brush Checker()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, 8, 8))));
        group.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8)), null, new GeometryGroup { Children = { new RectangleGeometry(new Rect(0, 0, 4, 4)), new RectangleGeometry(new Rect(4, 4, 4, 4)) } }));
        var brush = new DrawingBrush(group) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 8, 8), ViewportUnits = BrushMappingMode.Absolute };
        brush.Freeze();
        return brush;
    }

    private UIElement BuildPopup()
    {
        // Saturation (left to right) and brightness (top to bottom) of the current hue.
        var sv = new Grid { Width = Width0, Height = SvHeight, Cursor = Cursors.Cross, Background = Brushes.Transparent, ClipToBounds = true };
        sv.Children.Add(new Rectangle { Fill = new LinearGradientBrush(new GradientStopCollection { new(Colors.White, 0), _hueStop }, new Point(0, 0), new Point(1, 0)), RadiusX = 4, RadiusY = 4 });
        sv.Children.Add(new Rectangle { Fill = new LinearGradientBrush(new GradientStopCollection { new(Colors.Transparent, 0), new(Colors.Black, 1) }, new Point(0, 0), new Point(0, 1)), RadiusX = 4, RadiusY = 4 });
        var marker = new Ellipse { Width = 14, Height = 14, Stroke = Brushes.White, StrokeThickness = 2, Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 3, ShadowDepth = 0, Opacity = 0.7 } };
        _svMarker.Children.Add(marker);
        Canvas.SetLeft(marker, -7); Canvas.SetTop(marker, -7);
        var svLayer = new Canvas { IsHitTestVisible = false };
        svLayer.Children.Add(_svMarker);
        sv.Children.Add(svLayer);
        Drag(sv, p => { _s = Math.Clamp(p.X / Width0, 0, 1); _v = 1 - Math.Clamp(p.Y / SvHeight, 0, 1); });

        var hue = Bar(new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromRgb(255, 0, 0), 0), new(Color.FromRgb(255, 255, 0), 1 / 6.0), new(Color.FromRgb(0, 255, 0), 2 / 6.0),
            new(Color.FromRgb(0, 255, 255), 0.5), new(Color.FromRgb(0, 0, 255), 4 / 6.0), new(Color.FromRgb(255, 0, 255), 5 / 6.0), new(Color.FromRgb(255, 0, 0), 1),
        }, new Point(0, 0), new Point(1, 0)), _hueMarker);
        Drag(hue, p => _h = Math.Clamp(p.X / Width0, 0, 1) * 360);

        var alpha = Bar(Checker(), _alphaMarker);
        alpha.Children.Insert(1, new Rectangle { RadiusX = 4, RadiusY = 4, Fill = new LinearGradientBrush(new GradientStopCollection { new(Colors.Transparent, 0), _alphaEnd }, new Point(0, 0), new Point(1, 0)) });
        Drag(alpha, p => _a = Math.Clamp(p.X / Width0, 0, 1));

        var panel = new StackPanel { Width = Width0 };
        panel.Children.Add(sv);
        hue.Margin = new Thickness(0, 12, 0, 0);
        alpha.Margin = new Thickness(0, 10, 0, 0);
        panel.Children.Add(hue);
        panel.Children.Add(alpha);
        _preview.Margin = new Thickness(0, 12, 0, 0);
        panel.Children.Add(_preview);

        var border = new Border { Padding = new Thickness(12), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Margin = new Thickness(8), Child = panel };
        border.SetResourceReference(Border.BackgroundProperty, "Ns.Brush.Popover");
        border.SetResourceReference(Border.BorderBrushProperty, "Ns.Brush.Border");
        border.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 4, Opacity = 0.35, Direction = 270 };
        return border;
    }

    private static Grid Bar(Brush track, Canvas marker)
    {
        var grid = new Grid { Width = Width0, Height = BarHeight, Cursor = Cursors.Hand, Background = Brushes.Transparent };
        grid.Children.Add(new Rectangle { Fill = track, RadiusX = 4, RadiusY = 4 });
        var thumb = new Border { Width = 6, Height = BarHeight + 6, CornerRadius = new CornerRadius(3), BorderBrush = Brushes.White, BorderThickness = new Thickness(2), Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 3, ShadowDepth = 0, Opacity = 0.7 } };
        marker.Children.Add(thumb);
        Canvas.SetLeft(thumb, -3); Canvas.SetTop(thumb, -3);
        marker.IsHitTestVisible = false;
        grid.Children.Add(marker);
        return grid;
    }

    private void Drag(UIElement element, Action<Point> apply)
    {
        void Move(MouseEventArgs e)
        {
            apply(e.GetPosition(element));
            Commit();
        }

        element.MouseLeftButtonDown += (_, e) => { element.CaptureMouse(); Move(e); e.Handled = true; };
        element.MouseMove += (_, e) => { if (element.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) Move(e); };
        element.MouseLeftButtonUp += (_, _) => element.ReleaseMouseCapture();
    }

    private void Commit()
    {
        var (r, g, b) = HsvToRgb(_h, _s, _v);
        var hex = NsColor.ToHex(_a < 1 ? [r, g, b, _a] : [r, g, b]);
        _internal = true;
        try { ColorHex = hex; }
        finally { _internal = false; }
        UpdateVisuals();
        ColorPicked?.Invoke(this, hex);
    }

    private void OnColorHexChanged(string? value)
    {
        if (!_internal && NsColor.Parse(value) is { } p)
        {
            RgbToHsv(p[0], p[1], p[2], out var h, out _s, out _v);
            if (_s > 0 && _v > 0) _h = h;       // keep the hue while the color is grey or black
            _a = p.Length > 3 ? p[3] : 1;
        }

        UpdateVisuals();
    }

    private void UpdateVisuals()
    {
        var (r, g, b) = HsvToRgb(_h, _s, _v);
        var color = Color.FromArgb((byte)Math.Round(_a * 255), (byte)Math.Round(r), (byte)Math.Round(g), (byte)Math.Round(b));
        var opaque = Color.FromRgb(color.R, color.G, color.B);
        var (hr, hg, hb) = HsvToRgb(_h, 1, 1);
        _chip.Background = new SolidColorBrush(color);
        _chip.BorderThickness = new Thickness(1);
        _chip.SetResourceReference(Border.BorderBrushProperty, "Ns.Brush.Border");
        _hueStop.Color = Color.FromRgb((byte)Math.Round(hr), (byte)Math.Round(hg), (byte)Math.Round(hb));
        _alphaEnd.Color = opaque;
        _preview.Background = new SolidColorBrush(color);
        Canvas.SetLeft(_svMarker, _s * Width0); Canvas.SetTop(_svMarker, (1 - _v) * SvHeight);
        Canvas.SetLeft(_hueMarker, _h / 360 * Width0); Canvas.SetTop(_hueMarker, 0);
        Canvas.SetLeft(_alphaMarker, _a * Width0); Canvas.SetTop(_alphaMarker, 0);
    }

    private static (double R, double G, double B) HsvToRgb(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        var c = v * s; var x = c * (1 - Math.Abs(h / 60 % 2 - 1)); var m = v - c;
        var (r, g, b) = h < 60 ? (c, x, 0.0) : h < 120 ? (x, c, 0.0) : h < 180 ? (0.0, c, x) : h < 240 ? (0.0, x, c) : h < 300 ? (x, 0.0, c) : (c, 0.0, x);
        return ((r + m) * 255, (g + m) * 255, (b + m) * 255);
    }

    private static void RgbToHsv(double r, double g, double b, out double h, out double s, out double v)
    {
        r /= 255; g /= 255; b /= 255;
        var max = Math.Max(r, Math.Max(g, b)); var min = Math.Min(r, Math.Min(g, b)); var d = max - min;
        v = max; s = max == 0 ? 0 : d / max;
        h = d == 0 ? 0 : max == r ? ((g - b) / d % 6) * 60 : max == g ? ((b - r) / d + 2) * 60 : ((r - g) / d + 4) * 60;
        if (h < 0) h += 360;
    }
}
