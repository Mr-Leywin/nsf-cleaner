using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NsfCleaner.Tests.TestSupport;

/// <summary>
/// One STA thread with the app's <see cref="System.Windows.Application"/> and its resources
/// (themes, templates), for rendering views off screen. WPF binding errors are collected so
/// tests can fail on them.
/// </summary>
internal static class WpfHost
{
    private static readonly Lazy<Dispatcher> UiThread = new(Start, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly ConcurrentQueue<string> Errors = new();

    public static Dispatcher Dispatcher => UiThread.Value;

    /// <summary>Runs <paramref name="work"/> on the UI thread (async continuations stay there).</summary>
    public static Task RunAsync(Func<Task> work) => Dispatcher.InvokeAsync(work).Task.Unwrap();

    public static IReadOnlyList<string> TakeBindingErrors()
    {
        var list = new List<string>();
        while (Errors.TryDequeue(out var error))
        {
            list.Add(error);
        }

        return list;
    }

    /// <summary>Lays out <paramref name="view"/> on the theme background at the given size and renders it.</summary>
    public static BitmapSource Render(FrameworkElement view, double width, double height)
    {
        var host = new System.Windows.Controls.Border
        {
            Background = Brushes.Black,
            Width = width,
            Height = height,
            Padding = new Thickness(24),
            Child = view,
        };
        host.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "Brush.Background");
        TextElement.SetFontFamily(host, (FontFamily)System.Windows.Application.Current.FindResource("Font.Text"));
        TextElement.SetFontSize(host, 14);
        TextElement.SetForeground(host, (Brush)System.Windows.Application.Current.FindResource("Brush.TextPrimary"));

        host.Measure(new Size(width, height));
        host.Arrange(new Rect(0, 0, width, height));
        DoEvents();
        host.UpdateLayout();
        DoEvents();

        var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(host);
        host.Child = null;
        return bitmap;
    }

    /// <summary>Writes the image when NSFCLEANER_SNAPSHOT_DIR is set (for looking at the UI).</summary>
    public static void Save(BitmapSource image, string name)
    {
        var folder = Environment.GetEnvironmentVariable("NSFCLEANER_SNAPSHOT_DIR");
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        Directory.CreateDirectory(folder);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(file);
    }

    /// <summary>Lets pending bindings, layout and rendering work run.</summary>
    public static void DoEvents()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    private static Dispatcher Start()
    {
        Dispatcher? dispatcher = null;
        Exception? failure = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            try
            {
                // A plain Application, never the app's own: App.OnStartup would run as soon as the
                // dispatcher starts (real settings, real log folder, a real window).
                var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Resources.MergedDictionaries.Add(new Nightshift.Design.Wpf.NsTokens());
                app.Resources.MergedDictionaries.Add(new Nightshift.Design.Wpf.NsControls());
                // NSFCLEANER_THEME picks the theme for snapshots (default: Nightshift Koyu).
                Nightshift.Design.Wpf.NsThemeManager.Initialize(app, Environment.GetEnvironmentVariable("NSFCLEANER_THEME") ?? "nightshift-dark");
                foreach (var file in new[] { "Controls", "AppResources" }) // same order as App.xaml
                {
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri($"pack://application:,,,/NSFCleaner;component/Themes/{file}.xaml", UriKind.Absolute),
                    });
                }
                PresentationTraceSources.Refresh();
                PresentationTraceSources.DataBindingSource.Listeners.Add(new Collector());
                PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
                dispatcher = Dispatcher.CurrentDispatcher;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                ready.Set();
            }

            if (failure is null)
            {
                Dispatcher.Run();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Name = "WPF test UI";
        thread.Start();
        ready.Wait();
        return dispatcher ?? throw new InvalidOperationException("The WPF test host could not start.", failure);
    }

    private sealed class Collector : TraceListener
    {
        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message)
        {
            if (message is not null)
            {
                Errors.Enqueue(message);
            }
        }
    }
}
