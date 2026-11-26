using NsfCleaner.Tests.TestSupport;
using NsfCleaner.UI.Services.Logging;
using NsfCleaner.UI.ViewModels;
using Serilog;

namespace NsfCleaner.Tests.UI;

/// <summary>
/// The diagnostic log's file sink, in folders under %TEMP%: it opens its file at start, moves
/// elsewhere (and says why) when the file cannot be written, never stays silent, and the UI
/// shows when the log is not where it should be. The app's real log is never touched.
/// </summary>
public class ResilientFileSinkTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly LogHealth _health = new();
    private DateTime _now = new(2026, 11, 26, 10, 0, 0, DateTimeKind.Local);

    public void Dispose() => _temp.Dispose();

    private string Primary => _temp.Combine("data", "logs");

    private string Fallback => _temp.Combine("temp", "logs");

    [Fact]
    public void The_file_is_opened_at_start_and_every_line_reaches_it_at_once()
    {
        using var sink = Sink();
        sink.Open();

        Assert.Equal(LogHealthState.Ok, _health.State);
        Assert.Equal(Path.Combine(Primary, "nsfcleaner-20261126.log"), _health.FilePath);
        Assert.True(File.Exists(_health.FilePath));
        Assert.False(_health.HasProblem);

        using var logger = Logger(sink);
        logger.Information("Scan of {Root} finished", @"C:\");

        // Read while the app still runs: nothing waits in a buffer (a killed process loses nothing).
        var text = ReadShared(_health.FilePath!);
        Assert.Contains("[INF]", text);
        Assert.Contains(@"Scan of C:\ finished", text);
    }

    [Fact]
    public void Another_instance_writing_the_day_file_moves_this_one_to_the_next_in_sequence()
    {
        Directory.CreateDirectory(Primary);
        using var other = new FileStream(Path.Combine(Primary, "nsfcleaner-20261126.log"), FileMode.Append, FileAccess.Write, FileShare.Read);

        using var sink = Sink();
        sink.Open();

        Assert.Equal(LogHealthState.Ok, _health.State);
        Assert.Equal(Path.Combine(Primary, "nsfcleaner-20261126_001.log"), _health.FilePath);
    }

    [Fact]
    public void A_day_file_that_cannot_be_written_moves_to_a_file_of_its_own_and_says_why()
    {
        using var sink = Sink(open: (path, mode) => path.EndsWith("20261126.log", StringComparison.Ordinal)
            ? throw new UnauthorizedAccessException("Access to the path is denied.")
            : new FileStream(path, mode, FileAccess.Write, FileShare.Read | FileShare.Delete));
        sink.Open();

        Assert.Equal(LogHealthState.Fallback, _health.State);
        Assert.True(_health.HasProblem);
        Assert.StartsWith("Günün günlük dosyasına yazılamadı", _health.Problem);
        Assert.Contains("UnauthorizedAccessException", _health.Detail);
        Assert.Contains($"-p{Environment.ProcessId}-", Path.GetFileName(_health.FilePath));
        Assert.StartsWith(Primary, _health.FilePath);

        var first = Lines(_health.FilePath!)[0];
        Assert.Contains("[WRN]", first);
        Assert.Contains("UnauthorizedAccessException", first); // the reason is in the log itself
    }

    [Fact]
    public void An_unusable_data_folder_sends_the_log_to_the_fallback_folder()
    {
        Directory.CreateDirectory(_temp.Combine("data"));
        File.WriteAllText(Primary, "a file where the log folder should be");

        using var sink = Sink();
        sink.Open();

        Assert.Equal(LogHealthState.Fallback, _health.State);
        Assert.StartsWith("Günlük klasörüne yazılamadı", _health.Problem);
        Assert.Equal(Path.Combine(Fallback, "nsfcleaner-20261126.log"), _health.FilePath);
    }

    [Fact]
    public void While_nothing_can_be_written_lines_are_kept_and_written_once_it_works_again()
    {
        var blocked = true;
        using var sink = Sink(open: (path, mode) => blocked
            ? throw new IOException("The device is not ready.", unchecked((int)0x80070015))
            : new FileStream(path, mode, FileAccess.Write, FileShare.Read | FileShare.Delete));
        sink.Open();
        Assert.Equal(LogHealthState.Failed, _health.State);
        Assert.Null(_health.FilePath);
        Assert.Contains("0x80070015", _health.Detail);

        using var logger = Logger(sink);
        logger.Information("first");
        logger.Warning("second");

        blocked = false;
        _now = _now.AddSeconds(10);
        logger.Information("too early to try again");
        Assert.Equal(LogHealthState.Failed, _health.State);

        _now = _now.AddSeconds(30);
        logger.Information("third");

        Assert.Equal(LogHealthState.Ok, _health.State);
        var lines = Lines(_health.FilePath!);
        Assert.Equal(["first", "second", "too early to try again", "third"], lines.Select(l => l[(l.IndexOf(": ", StringComparison.Ordinal) + 2)..]));
    }

    [Fact]
    public void A_new_day_starts_a_new_file()
    {
        _now = new DateTime(2026, 11, 26, 23, 59, 59, DateTimeKind.Local);
        using var sink = Sink();
        using var logger = Logger(sink);
        logger.Information("before midnight");

        _now = _now.AddSeconds(2);
        logger.Information("after midnight");

        Assert.Contains("before midnight", File.ReadAllText(Path.Combine(Primary, "nsfcleaner-20261126.log")));
        Assert.Contains("after midnight", ReadShared(Path.Combine(Primary, "nsfcleaner-20261127.log")));
    }

    [Fact]
    public void Only_the_newest_log_files_are_kept()
    {
        Directory.CreateDirectory(Primary);
        for (var day = 1; day <= 5; day++)
        {
            var old = Path.Combine(Primary, $"nsfcleaner-202611{day:00}.log");
            File.WriteAllText(old, "old");
            File.SetLastWriteTime(old, _now.AddDays(-30 + day));
        }

        var unrelated = Path.Combine(Primary, "notes.txt");
        File.WriteAllText(unrelated, "kept");

        using var sink = Sink(retained: 3);
        sink.Open();

        Assert.Equal(
            ["nsfcleaner-20261104.log", "nsfcleaner-20261105.log", "nsfcleaner-20261126.log"],
            Directory.GetFiles(Primary, "nsfcleaner-*.log").Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.True(File.Exists(unrelated));
    }

    [Fact]
    public void The_sidebar_and_settings_show_a_log_that_is_not_where_it_should_be()
    {
        using var ui = new UiHarness();
        var health = ui.Get<LogHealth>();
        var settings = ui.Get<SettingsViewModel>();
        Assert.False(ui.Main.HasLogProblem); // tests write no log file; nothing to warn about

        var fallbackFile = Path.Combine(Fallback, "nsfcleaner-20261126.log");
        health.Report(LogHealthState.Fallback, fallbackFile, "Günlük klasörüne yazılamadı; günlük geçici klasöre yazılıyor.", "IOException 0x80070005: denied");

        Assert.True(ui.Main.HasLogProblem);
        Assert.StartsWith("Günlük klasörüne yazılamadı", ui.Main.LogProblem);
        Assert.True(settings.HasLogProblem);
        Assert.Equal(health.Problem, settings.LogStatus);
        Assert.Equal(fallbackFile, settings.LogFile);
        Assert.Contains("0x80070005", settings.LogDetail);

        ui.Main.ShowLogDetailsCommand.Execute(null);
        Assert.Same(settings, ui.Navigation.CurrentPage);

        settings.OpenLogFolderCommand.Execute(null); // the folder actually written to
        Assert.Equal([Fallback], ui.Shell.OpenedFolders);
    }

    private ResilientFileSink Sink(Func<string, FileMode, Stream>? open = null, int retained = 14) =>
        new([Primary, Fallback], _health, retained, () => _now, open);

    private static Serilog.Core.Logger Logger(ResilientFileSink sink) =>
        new LoggerConfiguration().MinimumLevel.Information().WriteTo.Sink(sink).CreateLogger();

    private static string[] Lines(string path) =>
        ReadShared(path).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
