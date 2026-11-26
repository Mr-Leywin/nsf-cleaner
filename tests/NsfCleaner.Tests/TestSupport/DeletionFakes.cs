using System.Text;
using NsfCleaner.Core.Deletion;

namespace NsfCleaner.Tests.TestSupport;

/// <summary>
/// Stands in for the Windows Recycle Bin in tests. "Recycled" items are moved into a private
/// temp folder laid out like a real user bin (<c>X:\$Recycle.Bin\&lt;SID&gt;</c>): the data as
/// <c>$R…</c>, a version 2 record as <c>$I…</c>. The item-by-item emptier works on that folder,
/// so the user's real Recycle Bin is never filled, read or emptied.
/// </summary>
internal sealed class FakeShellRecycleBin : IShellRecycleBin, IRecycleBinStorage, IDisposable
{
    private readonly TempDirectory _bin = new();
    private int _next;

    /// <summary>Every call, in order (<c>recycle:path</c> / <c>empty:root</c>).</summary>
    public List<string> Calls { get; } = [];

    public Func<string, bool> Refuse { get; set; } = _ => false;

    public RecycleStatus? ForcedStatus { get; set; }

    /// <summary>Runs before each item is recycled (e.g. to press "Durdur" in the middle of a batch).</summary>
    public Action<string>? BeforeEach { get; set; }

    /// <summary>The fake user bin folder.</summary>
    public string BinPath => _bin.Path;

    /// <summary>When <c>false</c> the volume "has no bin folder" and the executor falls back to the shell's Empty.</summary>
    public bool HasBinFolder { get; set; } = true;

    public int ChangedNotifications { get; private set; }

    /// <summary>Items in the fake bin (one per <c>$I</c> record).</summary>
    public int ItemCount => Directory.GetFiles(_bin.Path, "$I*").Length;

    public IReadOnlyList<RecycleOutcome> Recycle(IReadOnlyList<string> paths, CancellationToken cancellationToken = default, Action<RecycleOutcome>? itemDone = null)
    {
        var outcomes = new List<RecycleOutcome>();
        foreach (var path in paths)
        {
            BeforeEach?.Invoke(path);
            if (cancellationToken.IsCancellationRequested)
            {
                outcomes.Add(new RecycleOutcome(path, RecycleStatus.Cancelled));
                continue;
            }

            Calls.Add("recycle:" + path);
            if (Refuse(path))
            {
                outcomes.Add(Done(new RecycleOutcome(path, RecycleStatus.Failed, "refused")));
                continue;
            }

            try
            {
                Put(path);
                outcomes.Add(Done(new RecycleOutcome(path, ForcedStatus ?? RecycleStatus.Recycled)));
            }
            catch (IOException ex)
            {
                outcomes.Add(Done(new RecycleOutcome(path, RecycleStatus.Failed, ex.Message)));
            }
        }

        return outcomes;

        RecycleOutcome Done(RecycleOutcome outcome)
        {
            itemDone?.Invoke(outcome);
            return outcome;
        }
    }

    /// <summary>Moves a file or folder into the fake bin as a <c>$R</c>/<c>$I</c> pair.</summary>
    public void Put(string path)
    {
        var isFolder = Directory.Exists(path);
        var id = $"{++_next:X6}" + (isFolder ? string.Empty : System.IO.Path.GetExtension(path));
        var data = System.IO.Path.Combine(_bin.Path, "$R" + id);
        long size;
        if (isFolder)
        {
            size = new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
            Directory.Move(path, data);
        }
        else
        {
            size = new FileInfo(path).Length;
            File.Move(path, data);
        }

        File.WriteAllBytes(System.IO.Path.Combine(_bin.Path, "$I" + id), Record(path, size));
    }

    public string? Empty(string volumeRoot)
    {
        Calls.Add("empty:" + volumeRoot);
        return null;
    }

    public string? UserBinFolder(string volumeRoot) => HasBinFolder ? _bin.Path : null;

    public void Changed(string volumeRoot) => ChangedNotifications++;

    public void Dispose() => _bin.Dispose();

    /// <summary>A version 2 <c>$I</c> record: version, size, deletion time, name length, name.</summary>
    private static byte[] Record(string originalPath, long size)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode);
        writer.Write(2L);
        writer.Write(size);
        writer.Write(DateTime.UtcNow.ToFileTimeUtc());
        writer.Write(originalPath.Length + 1);
        writer.Write(Encoding.Unicode.GetBytes(originalPath + "\0"));
        writer.Flush();
        return stream.ToArray();
    }
}

internal sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}
