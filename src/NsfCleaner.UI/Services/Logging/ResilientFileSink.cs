using System.Globalization;
using System.IO;
using System.Text;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting;
using Serilog.Formatting.Display;

namespace NsfCleaner.UI.Services.Logging;

/// <summary>
/// Writes the diagnostic log, one file per day (<c>nsfcleaner-yyyyMMdd.log</c>).
/// <para>
/// Serilog's own file sink opens its file on the first event and, when that fails for any
/// reason other than another process holding it, swallows the error and stays silent for the
/// next half hour: a whole session can pass without a single line and without anyone noticing.
/// This sink opens the file when the app starts, so a problem is known before anything else
/// happens. When the day's file cannot be written it moves to a file of its own, then to the
/// temp folder, and says why in the first line it writes there. While nothing can be written
/// it keeps the latest lines in memory and tries again. Its state goes to <see cref="LogHealth"/>,
/// which the UI shows.
/// </para>
/// Every line is handed to the operating system as soon as it is written, so closing the app
/// from Task Manager or a crash loses nothing; errors are also flushed to the disk itself.
/// </summary>
public sealed class ResilientFileSink : ILogEventSink, IDisposable
{
    public const string OutputTemplate = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";

    private const string Prefix = "nsfcleaner-";
    private const int MaxSequence = 9;
    private const int MaxPendingLines = 500;
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly object _sync = new();
    private readonly IReadOnlyList<string> _directories;
    private readonly LogHealth _health;
    private readonly int _retainedFiles;
    private readonly Func<DateTime> _now;
    private readonly Func<string, FileMode, Stream> _open;
    private readonly ITextFormatter _formatter = new MessageTemplateTextFormatter(OutputTemplate);
    private readonly Queue<byte[]> _pending = new();
    private Stream? _stream;
    private DateTime _fileDay;
    private DateTime _nextAttempt = DateTime.MinValue;
    private bool _disposed;

    /// <param name="directories">Where to write, in order of preference (the data folder first).</param>
    /// <param name="health">Receives the state after every change.</param>
    /// <param name="retainedFiles">Log files kept per folder; older ones are deleted when a file is opened.</param>
    /// <param name="now">Local time (tests).</param>
    /// <param name="open">Opens a log file (tests simulate failures here).</param>
    public ResilientFileSink(
        IReadOnlyList<string> directories,
        LogHealth health,
        int retainedFiles = 14,
        Func<DateTime>? now = null,
        Func<string, FileMode, Stream>? open = null)
    {
        ArgumentNullException.ThrowIfNull(directories);
        ArgumentNullException.ThrowIfNull(health);
        if (directories.Count == 0)
        {
            throw new ArgumentException("At least one log directory is needed.", nameof(directories));
        }

        _directories = directories;
        _health = health;
        _retainedFiles = Math.Max(1, retainedFiles);
        _now = now ?? (() => DateTime.Now);
        _open = open ?? OpenFile;
    }

    /// <summary>The file being written, if any.</summary>
    public string? CurrentPath { get; private set; }

    /// <summary>Opens today's file now (instead of on the first line) and reports the result.</summary>
    public void Open()
    {
        lock (_sync)
        {
            if (!_disposed && _stream is null)
            {
                OpenCore(_now());
            }
        }
    }

    public void Emit(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        var line = Render(logEvent);
        var important = logEvent.Level >= LogEventLevel.Error;

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            var now = _now();
            if (_stream is not null && now.Date != _fileDay)
            {
                // A new day: a new file.
                Close();
                _nextAttempt = DateTime.MinValue;
            }

            if (_stream is null && now >= _nextAttempt)
            {
                OpenCore(now);
            }

            Exception? error = null;
            if (_stream is not null && TryWrite(line, important, out error))
            {
                return;
            }

            if (_stream is not null)
            {
                // The open file stopped accepting lines (drive removed, disk full, access withdrawn).
                var broken = CurrentPath;
                Close();
                OpenCore(now, $"{broken}: yazma hatası: {(error is null ? "bilinmiyor" : Describe(error))}");
                if (_stream is not null && TryWrite(line, important, out _))
                {
                    return;
                }
            }

            Keep(line);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Close();
        }
    }

    private void OpenCore(DateTime now, string? earlierProblem = null)
    {
        var problems = new List<string>();
        if (earlierProblem is not null)
        {
            problems.Add(earlierProblem);
        }

        for (var index = 0; index < _directories.Count; index++)
        {
            var directory = _directories[index];
            try
            {
                Directory.CreateDirectory(directory);
            }
            catch (Exception ex) when (IsFileError(ex))
            {
                problems.Add($"{directory}: klasör oluşturulamadı: {Describe(ex)}");
                continue;
            }

            var dayFile = TryOpenDayFile(directory, now, problems);
            if (dayFile || TryOpenOwnFile(directory, now, problems))
            {
                var inDataFolder = index == 0;
                if (inDataFolder && dayFile)
                {
                    _health.Report(LogHealthState.Ok, CurrentPath, null, problems.Count == 0 ? null : string.Join(Environment.NewLine, problems));
                }
                else
                {
                    var problem = inDataFolder
                        ? "Günün günlük dosyasına yazılamadı; bu oturum ayrı bir günlük dosyasına yazılıyor."
                        : "Günlük klasörüne yazılamadı; günlük geçici klasöre yazılıyor.";
                    var detail = string.Join(Environment.NewLine, problems);
                    _health.Report(LogHealthState.Fallback, CurrentPath, problem, detail);
                    WriteNotice(now, $"{problem} Neden: {detail.Replace(Environment.NewLine, " | ", StringComparison.Ordinal)}");
                }

                ApplyRetention(directory);
                WritePending();
                return;
            }
        }

        _nextAttempt = now + RetryInterval;
        _health.Report(
            LogHealthState.Failed,
            null,
            "Günlük hiçbir yere yazılamıyor; son satırlar bellekte tutuluyor ve yeniden deneniyor.",
            string.Join(Environment.NewLine, problems));
    }

    /// <summary>The day's shared file, or the next in sequence while another instance holds it.</summary>
    private bool TryOpenDayFile(string directory, DateTime now, List<string> problems)
    {
        for (var sequence = 0; sequence <= MaxSequence; sequence++)
        {
            var path = Path.Combine(directory, DayFileName(now, sequence == 0 ? null : sequence));
            try
            {
                Attach(_open(path, FileMode.Append), path, now);
                return true;
            }
            catch (IOException ex) when (IsSharingViolation(ex))
            {
                // Another NSF Cleaner (e.g. the elevated copy starting up) writes it.
                continue;
            }
            catch (Exception ex) when (IsFileError(ex))
            {
                problems.Add($"{path}: {Describe(ex)}");
                return false;
            }
        }

        problems.Add($"{directory}: günün tüm günlük dosyaları başka işlemlerce kullanılıyor.");
        return false;
    }

    /// <summary>A new file for this process only: works where an existing file may not be changed.</summary>
    private bool TryOpenOwnFile(string directory, DateTime now, List<string> problems)
    {
        var name = $"{Prefix}{now:yyyyMMdd}-p{Environment.ProcessId}-{now:HHmmss}.log";
        var path = Path.Combine(directory, name);
        try
        {
            Attach(_open(path, FileMode.CreateNew), path, now);
            return true;
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            problems.Add($"{path}: {Describe(ex)}");
            return false;
        }
    }

    private void Attach(Stream stream, string path, DateTime now)
    {
        _stream = stream;
        CurrentPath = path;
        _fileDay = now.Date;
        _nextAttempt = DateTime.MinValue;
    }

    private bool TryWrite(byte[] line, bool flushToDisk, out Exception? error)
    {
        try
        {
            _stream!.Write(line);
            if (_stream is FileStream file)
            {
                file.Flush(flushToDisk);
            }
            else
            {
                _stream.Flush();
            }

            error = null;
            return true;
        }
        catch (Exception ex) when (IsFileError(ex) || ex is ObjectDisposedException)
        {
            error = ex;
            return false;
        }
    }

    private void WriteNotice(DateTime now, string message)
    {
        var line = $"{new DateTimeOffset(now):yyyy-MM-dd HH:mm:ss.fff zzz} [WRN] {typeof(ResilientFileSink).FullName}: {message}{Environment.NewLine}";
        TryWrite(Utf8.GetBytes(line), flushToDisk: true, out _);
    }

    private void WritePending()
    {
        while (_stream is not null && _pending.TryPeek(out var line))
        {
            if (!TryWrite(line, flushToDisk: false, out _))
            {
                return;
            }

            _pending.Dequeue();
        }
    }

    private void Keep(byte[] line)
    {
        _pending.Enqueue(line);
        while (_pending.Count > MaxPendingLines)
        {
            _pending.Dequeue();
        }
    }

    private void Close()
    {
        try
        {
            _stream?.Dispose();
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            // Closing a broken file: nothing more to save.
        }

        _stream = null;
        CurrentPath = null;
    }

    /// <summary>Keeps the newest log files of a folder; the oldest go (best effort).</summary>
    private void ApplyRetention(string directory)
    {
        try
        {
            var stale = new DirectoryInfo(directory)
                .EnumerateFiles(Prefix + "*.log")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Skip(_retainedFiles)
                .Where(f => !string.Equals(f.FullName, CurrentPath, StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var file in stale)
            {
                try
                {
                    file.Delete();
                }
                catch (Exception ex) when (IsFileError(ex))
                {
                    // Still open somewhere; it goes next time.
                }
            }
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            // Listing failed; retention is not worth a warning.
        }
    }

    private byte[] Render(LogEvent logEvent)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        _formatter.Format(logEvent, writer);
        return Utf8.GetBytes(writer.ToString());
    }

    private static string DayFileName(DateTime now, int? sequence) =>
        sequence is null ? $"{Prefix}{now:yyyyMMdd}.log" : $"{Prefix}{now:yyyyMMdd}_{sequence:000}.log";

    private static Stream OpenFile(string path, FileMode mode) =>
        new FileStream(path, mode, FileAccess.Write, FileShare.Read | FileShare.Delete, bufferSize: 1);

    private static bool IsSharingViolation(IOException ex) => (ex.HResult & 0xFFFF) is 32 or 33;

    private static bool IsFileError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException or ArgumentException;

    private static string Describe(Exception ex) => $"{ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}";
}
