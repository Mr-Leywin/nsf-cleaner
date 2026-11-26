using CommunityToolkit.Mvvm.ComponentModel;

namespace NsfCleaner.UI.Services.Logging;

public enum LogHealthState
{
    /// <summary>No file logging was set up (tests, design time).</summary>
    NotConfigured,

    /// <summary>Writing to the day's log file in the data folder.</summary>
    Ok,

    /// <summary>Writing, but not where expected (a file of its own, or the temp folder).</summary>
    Fallback,

    /// <summary>Nothing can be written.</summary>
    Failed,
}

/// <summary>
/// Whether the diagnostic log is being written, and where. The file sink reports here and the
/// UI shows a warning whenever the log is not where it should be, so a missing log is noticed
/// instead of found out after a problem.
/// </summary>
public sealed partial class LogHealth : ObservableObject
{
    private readonly object _sync = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem), nameof(IsWriting))]
    public partial LogHealthState State { get; private set; }

    /// <summary>The file being written, if any.</summary>
    [ObservableProperty]
    public partial string? FilePath { get; private set; }

    /// <summary>What went wrong, in Turkish (one sentence).</summary>
    [ObservableProperty]
    public partial string? Problem { get; private set; }

    /// <summary>The underlying errors (exception types, messages, codes) for the log and the report.</summary>
    [ObservableProperty]
    public partial string? Detail { get; private set; }

    /// <summary>The last message of Serilog's own error channel (a sink or template failing).</summary>
    [ObservableProperty]
    public partial string? LastInternalError { get; private set; }

    public bool HasProblem => State is LogHealthState.Fallback or LogHealthState.Failed;

    public bool IsWriting => State is LogHealthState.Ok or LogHealthState.Fallback;

    internal void Report(LogHealthState state, string? filePath, string? problem, string? detail)
    {
        lock (_sync)
        {
            State = state;
            FilePath = filePath;
            Problem = problem;
            Detail = detail;
        }
    }

    internal void ReportInternalError(string message)
    {
        lock (_sync)
        {
            LastInternalError = message.Trim();
        }
    }
}
