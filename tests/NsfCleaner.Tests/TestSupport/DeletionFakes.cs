using NsfCleaner.Core.Deletion;

namespace NsfCleaner.Tests.TestSupport;

/// <summary>
/// Stands in for the Windows Recycle Bin in tests: "recycled" items are moved into a private
/// temp folder (so they stay recoverable and the user's real Recycle Bin is never touched).
/// </summary>
internal sealed class FakeShellRecycleBin : IShellRecycleBin, IDisposable
{
    private readonly TempDirectory _bin = new();

    /// <summary>Every call, in order (<c>recycle:path</c> / <c>empty:root</c>).</summary>
    public List<string> Calls { get; } = [];

    public Func<string, bool> Refuse { get; set; } = _ => false;

    public RecycleStatus? ForcedStatus { get; set; }

    public string BinPath => _bin.Path;

    public IReadOnlyList<RecycleOutcome> Recycle(IReadOnlyList<string> paths)
    {
        var outcomes = new List<RecycleOutcome>();
        foreach (var path in paths)
        {
            Calls.Add("recycle:" + path);
            if (Refuse(path))
            {
                outcomes.Add(new RecycleOutcome(path, RecycleStatus.Failed, "refused"));
                continue;
            }

            try
            {
                var target = System.IO.Path.Combine(_bin.Path, Guid.NewGuid().ToString("N")[..8] + "-" + System.IO.Path.GetFileName(path));
                if (Directory.Exists(path))
                {
                    Directory.Move(path, target);
                }
                else
                {
                    File.Move(path, target);
                }

                outcomes.Add(new RecycleOutcome(path, ForcedStatus ?? RecycleStatus.Recycled));
            }
            catch (IOException ex)
            {
                outcomes.Add(new RecycleOutcome(path, RecycleStatus.Failed, ex.Message));
            }
        }

        return outcomes;
    }

    public string? Empty(string volumeRoot)
    {
        Calls.Add("empty:" + volumeRoot);
        return null;
    }

    public void Dispose() => _bin.Dispose();
}

internal sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}
