using System.Diagnostics;
using Serilog;

namespace NsfCleaner.UI.Helpers;

/// <summary>Debug builds: writes WPF binding errors to the log, so broken bindings do not go unnoticed.</summary>
internal sealed class BindingErrorListener : TraceListener
{
    [Conditional("DEBUG")]
    public static void Attach()
    {
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(new BindingErrorListener());
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
    }

    public override void Write(string? message)
    {
    }

    public override void WriteLine(string? message) => Log.Warning("WPF binding: {Message}", message);
}
