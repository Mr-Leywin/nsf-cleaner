using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Nightshift.Design.Wpf;

/// <summary>
/// A small picture of a theme: sidebar, card, text lines, primary button and status dots in the theme's own colors.
/// With <see cref="SplitTheme"/> set, that theme is cut diagonally into the lower right (for "follows the system").
/// </summary>
public sealed class NsThemeSwatch : Border
{
    public static readonly DependencyProperty ThemeProperty = DependencyProperty.Register(
        nameof(Theme), typeof(NsTheme), typeof(NsThemeSwatch), new PropertyMetadata(null, (d, _) => ((NsThemeSwatch)d).Rebuild()));

    public static readonly DependencyProperty SplitThemeProperty = DependencyProperty.Register(
        nameof(SplitTheme), typeof(NsTheme), typeof(NsThemeSwatch), new PropertyMetadata(null, (d, _) => ((NsThemeSwatch)d).Rebuild()));

    public NsTheme? Theme { get => (NsTheme?)GetValue(ThemeProperty); set => SetValue(ThemeProperty, value); }

    public NsTheme? SplitTheme { get => (NsTheme?)GetValue(SplitThemeProperty); set => SetValue(SplitThemeProperty, value); }

    public NsThemeSwatch()
    {
        Height = 80;
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        SnapsToDevicePixels = true;
        SizeChanged += (_, e) => Clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width, e.NewSize.Height), 7, 7);
        Rebuild();
    }

    private void Rebuild()
    {
        if (Theme is not { } a)
        {
            Child = null;
            return;
        }

        BorderBrush = Frozen(a.Color("--border"));
        var first = Build(a);
        if (SplitTheme is not { } b)
        {
            Child = first;
            return;
        }

        var second = Build(b);
        var grid = new Grid();
        grid.Children.Add(first);
        grid.Children.Add(second);
        grid.SizeChanged += (_, e) =>
        {
            var w = e.NewSize.Width; var h = e.NewSize.Height;
            var figure = new PathFigure(new Point(w, 0), [new LineSegment(new Point(w, h), true), new LineSegment(new Point(0, h), true)], true);
            second.Clip = new PathGeometry([figure]);
        };
        Child = grid;
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }

    private static Border Bar(NsTheme t, string token, double width, double height) => new()
    {
        Width = width, Height = height, CornerRadius = new CornerRadius(height / 2), Background = Frozen(t.Color(token)),
        HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 5),
    };

    private static Grid Build(NsTheme t)
    {
        var root = new Grid { Background = Frozen(t.Color("--background")) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });

        var side = new Border { Background = Frozen(t.Color("--sidebar")), Padding = new Thickness(8) };
        var lines = new StackPanel();
        lines.Children.Add(Bar(t, "--sidebar-foreground", 30, 5));
        lines.Children.Add(Bar(t, "--sidebar-foreground", 20, 5));
        lines.Children.Add(Bar(t, "--sidebar-foreground", 26, 5));
        side.Child = lines;
        root.Children.Add(side);

        var card = new Border
        {
            Margin = new Thickness(8), Padding = new Thickness(8), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
            Background = Frozen(t.Color("--card")), BorderBrush = Frozen(t.Color("--border")), VerticalAlignment = VerticalAlignment.Center,
        };
        var inner = new StackPanel();
        inner.Children.Add(Bar(t, "--foreground", 64, 5));
        inner.Children.Add(Bar(t, "--muted-foreground", 44, 4));
        var dots = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        dots.Children.Add(new Border { Width = 24, Height = 8, CornerRadius = new CornerRadius(3), Background = Frozen(t.Color("--primary")), Margin = new Thickness(0, 0, 5, 0) });
        foreach (var token in new[] { "--success", "--warning", "--destructive" })
            dots.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = Frozen(t.Color(token)), Margin = new Thickness(0, 1, 3, 0) });
        inner.Children.Add(dots);
        card.Child = inner;
        Grid.SetColumn(card, 1);
        root.Children.Add(card);
        return root;
    }
}
