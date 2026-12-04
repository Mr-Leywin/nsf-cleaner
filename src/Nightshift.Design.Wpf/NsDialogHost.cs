using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Nightshift.Design.Wpf;

public enum NsToastKind { Default, Success, Warning, Error }

/// <summary>
/// Wrap a window's content in this control to get shadcn-style dialogs (AlertDialog / Dialog) and toasts (sonner).
/// <code>await host.ShowAsync("Delete?", "This cannot be undone.", "Delete", "Cancel", danger: true)</code>
/// <code>host.ShowToast("Saved", "Settings were saved.", NsToastKind.Success)</code>
/// </summary>
public class NsDialogHost : ContentControl
{
    static NsDialogHost() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(NsDialogHost), new FrameworkPropertyMetadata(typeof(NsDialogHost)));

    public static readonly DependencyProperty IsOpenProperty =
        DependencyProperty.Register(nameof(IsOpen), typeof(bool), typeof(NsDialogHost), new PropertyMetadata(false));
    public static readonly DependencyProperty DialogProperty =
        DependencyProperty.Register(nameof(Dialog), typeof(object), typeof(NsDialogHost));

    public bool IsOpen { get => (bool)GetValue(IsOpenProperty); private set => SetValue(IsOpenProperty, value); }
    public object? Dialog { get => GetValue(DialogProperty); private set => SetValue(DialogProperty, value); }

    private TaskCompletionSource<bool>? _pending;
    private Panel? _toasts;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _toasts = GetTemplateChild("PART_Toasts") as Panel;
        if (GetTemplateChild("PART_Backdrop") is UIElement backdrop)
            backdrop.MouseLeftButtonDown += (_, _) => Close(false);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && IsOpen) { Close(false); e.Handled = true; } };
    }

    /// <summary>Shows a confirm dialog. Completes with true for the primary button, false otherwise.</summary>
    public Task<bool> ShowAsync(string title, string? description, string primaryText, string? secondaryText = "Vazgeç", bool danger = false, UIElement? body = null)
    {
        var panel = new StackPanel { MinWidth = 340 };
        panel.Children.Add(new TextBlock { Text = title, FontFamily = (FontFamily)FindResource("Ns.Font.Mono"), FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (description is not null)
            panel.Children.Add(new TextBlock { Text = description, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("Ns.Brush.MutedForeground") });
        if (body is not null) { if (body is FrameworkElement fe) fe.Margin = new Thickness(0, 14, 0, 0); panel.Children.Add(body); }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        if (secondaryText is not null)
        {
            var cancel = new Button { Content = secondaryText, Style = (Style)FindResource("Ns.Button.Outline"), Margin = new Thickness(0, 0, 8, 0) };
            cancel.Click += (_, _) => Close(false);
            buttons.Children.Add(cancel);
        }
        var ok = new Button { Content = primaryText, Style = (Style)FindResource(danger ? "Ns.Button.Destructive" : "Ns.Button.Primary") };
        ok.Click += (_, _) => Close(true);
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        return ShowContentAsync(panel);
    }

    /// <summary>Shows any content in the dialog layer; call <see cref="Close"/> to finish.</summary>
    public Task<bool> ShowContentAsync(UIElement content)
    {
        _pending?.TrySetResult(false);
        _pending = new TaskCompletionSource<bool>();
        Dialog = content;
        IsOpen = true;
        Dispatcher.BeginInvoke(() => (content as FrameworkElement)?.Focus(), DispatcherPriority.Input);
        return _pending.Task;
    }

    public void Close(bool result)
    {
        IsOpen = false;
        Dialog = null;
        var p = _pending; _pending = null;
        p?.TrySetResult(result);
    }

    /// <summary>Shows a toast in the bottom-right corner; it removes itself after the duration.</summary>
    public void ShowToast(string title, string? description = null, NsToastKind kind = NsToastKind.Default, double seconds = 4, string? actionText = null, Action? action = null)
    {
        if (_toasts is null) { ApplyTemplate(); }
        if (_toasts is null) return;

        var dot = kind switch { NsToastKind.Success => "Ns.Brush.Success", NsToastKind.Warning => "Ns.Brush.Warning", NsToastKind.Error => "Ns.Brush.Destructive", _ => null };
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (dot is not null)
            row.Children.Add(new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 6, 12, 0), VerticalAlignment = VerticalAlignment.Top, Fill = (Brush)FindResource(dot) });
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.Medium, TextWrapping = TextWrapping.Wrap });
        if (description is not null)
            text.Children.Add(new TextBlock { Text = description, FontSize = 13, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("Ns.Brush.MutedForeground") });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);

        var toast = new Border
        {
            Child = row, Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(16, 12, 16, 12), Opacity = 0,
            CornerRadius = (CornerRadius)FindResource("Ns.CornerRadius.Medium"), BorderThickness = new Thickness(1),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 20, ShadowDepth = 4, Direction = 270, Opacity = 0.3, Color = Colors.Black },
        };
        toast.SetResourceReference(Border.BackgroundProperty, "Ns.Brush.Popover");
        toast.SetResourceReference(Border.BorderBrushProperty, "Ns.Brush.Border");
        toast.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Ns.Brush.PopoverForeground");

        void Remove()
        {
            var fade = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(160));
            fade.Completed += (_, _) => _toasts.Children.Remove(toast);
            toast.BeginAnimation(OpacityProperty, fade);
        }
        if (actionText is not null && action is not null)
        {
            var b = new Button { Content = actionText, Style = (Style)FindResource("Ns.Button.Outline.Sm"), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            b.Click += (_, _) => { action(); Remove(); };
            Grid.SetColumn(b, 2);
            row.Children.Add(b);
        }
        _toasts.Children.Add(toast);
        toast.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) => { timer.Stop(); Remove(); };
        timer.Start();
    }
}
