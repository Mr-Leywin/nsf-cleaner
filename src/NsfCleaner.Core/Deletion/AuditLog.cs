using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Config;
using NsfCleaner.Core.Models;

namespace NsfCleaner.Core.Deletion;

/// <summary>
/// One line of an audit log (JSON Lines). <see cref="Type"/> is <c>session</c> (first line),
/// <c>item</c> (one per candidate) or <c>summary</c> (last line).
/// </summary>
public sealed record AuditRecord
{
    public required string Type { get; init; }

    public DateTimeOffset Time { get; init; }

    // ----- session
    public string? SessionId { get; init; }

    public bool? DryRun { get; init; }

    public DeleteMode? Mode { get; init; }

    public bool? DeleteCachesPermanently { get; init; }

    public string? AppVersion { get; init; }

    public int? ItemCount { get; init; }

    // ----- item
    public string? Path { get; init; }

    public CandidateKind? Kind { get; init; }

    public CleanupCategory? Category { get; init; }

    public RiskLevel? Level { get; init; }

    public CleanupOutcome? Outcome { get; init; }

    public DeletionMethod? Method { get; init; }

    public long? Bytes { get; init; }

    public long? Files { get; init; }

    public string? Reason { get; init; }

    public int? FailureCount { get; init; }

    /// <summary>The first failures of the item (the rest are counted only).</summary>
    public IReadOnlyList<CleanupFailure>? Failures { get; init; }

    /// <summary>Exclusion rules whose lock the user lifted for this item.</summary>
    public IReadOnlyList<string>? LiftedLocks { get; init; }

    // ----- summary
    public bool? Cancelled { get; init; }

    public long? TotalBytes { get; init; }

    public IReadOnlyDictionary<CleanupOutcome, int>? Outcomes { get; init; }
}

/// <summary>The headline of one audit log, for the history list.</summary>
/// <param name="FilePath">The log file.</param>
/// <param name="Session">The first line (when, which mode, dry run).</param>
/// <param name="Summary">The last line; <c>null</c> when the run never finished (closed app, power loss).</param>
/// <param name="Outcomes">Items per outcome: from the summary, or counted from the items of an unfinished run.</param>
/// <param name="TotalBytes">Bytes removed (moved to the Recycle Bin or freed).</param>
public sealed record AuditSessionInfo(
    string FilePath,
    AuditRecord? Session,
    AuditRecord? Summary,
    IReadOnlyDictionary<CleanupOutcome, int> Outcomes,
    long TotalBytes)
{
    public DateTimeOffset Time => Session?.Time ?? Summary?.Time ?? File.GetLastWriteTimeUtc(FilePath);

    public bool DryRun => Session?.DryRun == true;

    public bool IsComplete => Summary is not null;

    public bool Cancelled => Summary?.Cancelled == true;

    public int Count(CleanupOutcome outcome) => Outcomes.GetValueOrDefault(outcome);
}

/// <summary>
/// Append-only audit log of one cleanup run in <c>history\cleanup-*.jsonl</c>. Every line is
/// written in one piece and flushed to disk before the next item is touched, so a crash or
/// power loss leaves at most an incomplete last line (which <see cref="Read"/> ignores).
/// </summary>
public sealed class AuditLog : IDisposable
{
    internal const int MaxFailuresPerItem = 20;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // keep Turkish letters readable in the file
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly FileStream _stream;
    private readonly Lock _lock = new();

    private AuditLog(string filePath, FileStream stream)
    {
        FilePath = filePath;
        _stream = stream;
    }

    public string FilePath { get; }

    /// <summary>Creates a new log file. Throws <see cref="IOException"/>/<see cref="UnauthorizedAccessException"/> when that is impossible.</summary>
    public static AuditLog Create(string directory, DateTimeOffset now, string sessionId)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Join(directory, $"cleanup-{now.ToLocalTime():yyyyMMdd-HHmmss}-{sessionId[..8]}.jsonl");
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, bufferSize: 4096, FileOptions.WriteThrough);
        return new AuditLog(path, stream);
    }

    public void Append(AuditRecord record)
    {
        var line = JsonSerializer.SerializeToUtf8Bytes(record, Options);
        var buffer = new byte[line.Length + 1];
        line.CopyTo(buffer, 0);
        buffer[^1] = (byte)'\n';

        lock (_lock)
        {
            _stream.Write(buffer);
            _stream.Flush(flushToDisk: true);
        }
    }

    public void Dispose() => _stream.Dispose();

    /// <summary>Reads a log; lines that cannot be parsed (an interrupted last line) are skipped.</summary>
    public static IReadOnlyList<AuditRecord> Read(string filePath)
    {
        var records = new List<AuditRecord>();
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                if (JsonSerializer.Deserialize<AuditRecord>(line, Options) is { } record)
                {
                    records.Add(record);
                }
            }
            catch (JsonException)
            {
                // incomplete or foreign line
            }
        }

        return records;
    }

    /// <summary>
    /// The first and last line of a log without reading the items in between, so a long history
    /// lists quickly. A run without a summary line is counted from its items instead.
    /// </summary>
    public static AuditSessionInfo ReadSummary(string filePath)
    {
        const int TailBytes = 64 * 1024;
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        AuditRecord? session;
        using (var reader = new StreamReader(stream, leaveOpen: true))
        {
            session = Parse(reader.ReadLine());
        }

        AuditRecord? summary = null;
        var tailStart = Math.Max(0, stream.Length - TailBytes);
        stream.Position = tailStart;
        using (var reader = new StreamReader(stream, leaveOpen: true))
        {
            var lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
            for (var i = lines.Length - 1; i >= 0 && summary is null; i--)
            {
                if (i == 0 && tailStart > 0)
                {
                    break; // possibly cut in half by the tail window
                }

                if (Parse(lines[i]) is { Type: "summary" } record)
                {
                    summary = record;
                }
            }
        }

        if (summary is not null)
        {
            return new AuditSessionInfo(
                filePath,
                session?.Type == "session" ? session : null,
                summary,
                summary.Outcomes ?? new Dictionary<CleanupOutcome, int>(),
                summary.TotalBytes ?? 0);
        }

        var items = Read(filePath).Where(r => r.Type == "item").ToList();
        return new AuditSessionInfo(
            filePath,
            session?.Type == "session" ? session : null,
            null,
            items.Where(r => r.Outcome is not null).GroupBy(r => r.Outcome!.Value).ToDictionary(g => g.Key, g => g.Count()),
            items.Sum(r => r.Bytes ?? 0));
    }

    private static AuditRecord? Parse(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<AuditRecord>(line, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Audit logs in a folder, newest first.</summary>
    public static IReadOnlyList<string> List(string directory) =>
        Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "cleanup-*.jsonl").OrderByDescending(Path.GetFileName, StringComparer.Ordinal).ToList()
            : [];
}
