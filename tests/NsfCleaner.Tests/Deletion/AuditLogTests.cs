using NsfCleaner.Core.Deletion;
using NsfCleaner.Tests.TestSupport;

namespace NsfCleaner.Tests.Deletion;

/// <summary>Reading audit logs for the history list (temp files only).</summary>
public class AuditLogTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void The_summary_of_a_long_log_is_read_from_its_first_and_last_lines()
    {
        string path;
        using (var log = AuditLog.Create(_dir.Path, DateTimeOffset.Now, Guid.NewGuid().ToString("N")))
        {
            path = log.FilePath;
            log.Append(new AuditRecord { Type = "session", Time = DateTimeOffset.UtcNow, DryRun = false, Mode = Core.Config.DeleteMode.RecycleBin });
            for (var i = 0; i < 2000; i++)
            {
                log.Append(new AuditRecord { Type = "item", Path = $@"C:\data\{i}.bin", Outcome = CleanupOutcome.Recycled, Bytes = 10, Reason = new string('r', 40) });
            }

            log.Append(new AuditRecord
            {
                Type = "summary",
                TotalBytes = 20_000,
                Outcomes = new Dictionary<CleanupOutcome, int> { [CleanupOutcome.Recycled] = 2000 },
            });
        }

        Assert.True(new FileInfo(path).Length > 64 * 1024);

        var info = AuditLog.ReadSummary(path);

        Assert.True(info.IsComplete);
        Assert.False(info.DryRun);
        Assert.Equal(20_000, info.TotalBytes);
        Assert.Equal(2000, info.Count(CleanupOutcome.Recycled));
    }

    [Fact]
    public void A_log_without_a_summary_is_counted_from_its_items()
    {
        var path = _dir.CreateFile("cleanup-20261126-101500-abcdef12.jsonl",
            """
            {"type":"session","time":"2026-11-26T07:15:00+00:00","dryRun":true}
            {"type":"item","path":"C:\\a","outcome":"wouldClean","bytes":5}
            {"type":"item","path":"C:\\b","outcome":"failed"}
            {"type":"ite
            """);

        var info = AuditLog.ReadSummary(path);

        Assert.False(info.IsComplete);
        Assert.True(info.DryRun);
        Assert.Equal(5, info.TotalBytes);
        Assert.Equal((1, 1), (info.Count(CleanupOutcome.WouldClean), info.Count(CleanupOutcome.Failed)));
    }

    [Fact]
    public void An_empty_or_foreign_file_does_not_break_the_list()
    {
        var path = _dir.CreateFile("cleanup-20261126-101500-00000000.jsonl", "not json at all\n");

        var info = AuditLog.ReadSummary(path);

        Assert.Null(info.Session);
        Assert.False(info.IsComplete);
        Assert.Empty(info.Outcomes);
    }
}
