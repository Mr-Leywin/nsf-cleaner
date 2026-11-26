using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using static NsfCleaner.Core.Deletion.ShellInterop;

namespace NsfCleaner.Core.Deletion;

public enum RecycleStatus
{
    Recycled,

    /// <summary>Windows removed the item instead of recycling it (guarded against; reported if it ever happens).</summary>
    DeletedPermanently,

    Failed,

    /// <summary>Not touched: the user stopped the cleanup before Windows got to it.</summary>
    Cancelled,
}

public readonly record struct RecycleOutcome(string Path, RecycleStatus Status, string? Error = null);

/// <summary>The Windows Recycle Bin.</summary>
public interface IShellRecycleBin
{
    /// <summary>
    /// Moves items to the Recycle Bin. Never deletes permanently on its own: an item Windows
    /// would not recycle (no Recycle Bin on the drive, too large...) is refused and reported.
    /// A stop request ends the operation at the next item Windows reports; the items it did not
    /// reach come back as <see cref="RecycleStatus.Cancelled"/>.
    /// </summary>
    /// <param name="itemDone">Called as each item is finished (on the operation's thread).</param>
    IReadOnlyList<RecycleOutcome> Recycle(IReadOnlyList<string> paths, CancellationToken cancellationToken = default, Action<RecycleOutcome>? itemDone = null);

    /// <summary>
    /// Empties the Recycle Bin of a volume in one shell call (no progress, cannot be stopped).
    /// Used only where the bin has no folder of its own to work through item by item.
    /// Returns <c>null</c> on success, otherwise the error.
    /// </summary>
    string? Empty(string volumeRoot);
}

/// <summary>
/// Recycles through the shell's <c>IFileOperation</c> on a dedicated STA thread. Three
/// safeguards keep it from ever deleting permanently: a progress sink cancels any delete that
/// is not headed for the Recycle Bin, the "nuke" warning stays enabled, and every item's
/// outcome is verified (a recycled item has a new location inside the Recycle Bin).
/// </summary>
public sealed class ShellRecycleBin : IShellRecycleBin
{
    private const int BatchSize = 500;
    private const int RecycleBinAlreadyEmpty = unchecked((int)0x8000_FFFF); // E_UNEXPECTED

    /// <summary>Owner for any dialog Windows still shows (set by the UI to its main window).</summary>
    public IntPtr OwnerWindow { get; set; }

    public IReadOnlyList<RecycleOutcome> Recycle(IReadOnlyList<string> paths, CancellationToken cancellationToken = default, Action<RecycleOutcome>? itemDone = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var outcomes = new List<RecycleOutcome>(paths.Count);
        foreach (var batch in paths.Chunk(BatchSize))
        {
            if (cancellationToken.IsCancellationRequested)
            {
                outcomes.AddRange(batch.Select(p => new RecycleOutcome(p, RecycleStatus.Cancelled)));
                continue;
            }

            outcomes.AddRange(RunOnStaThread(() => RecycleBatch(batch, cancellationToken, itemDone)));
        }

        return outcomes;
    }

    public string? Empty(string volumeRoot)
    {
        var result = RunOnStaThread(() => SHEmptyRecycleBinW(OwnerWindow, volumeRoot, SherbNoConfirmation | SherbNoProgressUi | SherbNoSound));
        return result >= 0 || result == RecycleBinAlreadyEmpty ? null : FileDeleter.DescribeShellResult(result);
    }

    private List<RecycleOutcome> RecycleBatch(string[] paths, CancellationToken cancellationToken, Action<RecycleOutcome>? itemDone)
    {
        var outcomes = new Dictionary<string, RecycleOutcome>(StringComparer.OrdinalIgnoreCase);
        var pending = paths.ToList();

        // A refused item cancels the rest of its operation, so the remainder is retried without it.
        while (pending.Count > 0)
        {
            var sink = new RecycleSink(cancellationToken, itemDone);
            var operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(FileOperationClassId, throwOnError: true)!)!;
            var queued = new List<string>();
            int result;
            try
            {
                operation.SetOperationFlags(FofAllowUndo | FofNoConfirmation | FofSilent | FofNoErrorUi | FofNoConfirmMkdir | FofWantNukeWarning | FofxRecycleOnDelete);
                if (OwnerWindow != IntPtr.Zero)
                {
                    operation.SetOwnerWindow(OwnerWindow);
                }

                var cookie = operation.Advise(sink);
                foreach (var path in pending)
                {
                    try
                    {
                        var interfaceId = ShellItemInterfaceId;
                        SHCreateItemFromParsingName(path, IntPtr.Zero, ref interfaceId, out var item);
                        try
                        {
                            operation.DeleteItem(item, IntPtr.Zero);
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(item);
                        }

                        queued.Add(path);
                    }
                    catch (Exception ex) when (ex is COMException or ArgumentException or FileNotFoundException or UnauthorizedAccessException)
                    {
                        outcomes[path] = new RecycleOutcome(path, RecycleStatus.Failed, ex.Message);
                    }
                }

                result = queued.Count > 0 ? operation.PerformOperations() : 0;
                operation.Unadvise(cookie);
            }
            finally
            {
                Marshal.ReleaseComObject(operation);
            }

            var retry = new List<string>();
            foreach (var path in queued)
            {
                if (sink.Refused.Contains(path))
                {
                    outcomes[path] = new RecycleOutcome(path, RecycleStatus.Failed, "Windows bu öğeyi Geri Dönüşüm Kutusu'na taşıyamıyor; yalnızca kalıcı olarak silinebilir.");
                }
                else if (sink.Completed.TryGetValue(path, out var done))
                {
                    outcomes[path] = done;
                }
                else if (!Path.Exists(path))
                {
                    outcomes[path] = new RecycleOutcome(path, RecycleStatus.Recycled);
                }
                else if (sink.Aborted)
                {
                    outcomes[path] = new RecycleOutcome(path, RecycleStatus.Cancelled);
                }
                else
                {
                    retry.Add(path);
                }
            }

            if (retry.Count == 0 || retry.Count == pending.Count)
            {
                foreach (var path in retry)
                {
                    outcomes[path] = new RecycleOutcome(path, RecycleStatus.Failed, Describe(result));
                }

                break;
            }

            pending = retry;
        }

        return paths.Select(p => outcomes.TryGetValue(p, out var outcome) ? outcome : new RecycleOutcome(p, RecycleStatus.Failed, "İşlenemedi.")).ToList();
    }

    private static string Describe(int result) =>
        result >= 0 ? "Windows öğeyi işlemedi." : FileDeleter.DescribeShellResult(result);

    private static T RunOnStaThread<T>(Func<T> work)
    {
        T result = default!;
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception ex)
            {
                error = ExceptionDispatchInfo.Capture(ex);
            }
        })
        {
            IsBackground = true,
            Name = "NSF Cleaner shell operation",
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        error?.Throw();
        return result;
    }

    /// <summary>
    /// Vetoes any delete that would not go to the Recycle Bin, records each outcome, and ends the
    /// operation as soon as the user asks to stop: every callback the shell makes while it works
    /// (including progress updates during a large folder) answers E_ABORT then, which cancels the
    /// operation and everything still pending in it.
    /// </summary>
    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    internal sealed class RecycleSink(CancellationToken cancellationToken = default, Action<RecycleOutcome>? itemDone = null) : IFileOperationProgressSink
    {
        public HashSet<string> Refused { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, RecycleOutcome> Completed { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The operation was ended because the user asked to stop.</summary>
        public bool Aborted { get; private set; }

        public int PreDeleteItem(uint dwFlags, IShellItem psiItem)
        {
            if (IsHeadedForRecycleBin(dwFlags))
            {
                return Continue();
            }

            if (PathOf(psiItem) is { } path)
            {
                Refused.Add(path);
            }

            return ErrorAborted;
        }

        public int PostDeleteItem(uint dwFlags, IShellItem psiItem, int hrDelete, IShellItem? psiNewlyCreated)
        {
            if (PathOf(psiItem) is { } path)
            {
                var outcome = hrDelete < 0
                    ? new RecycleOutcome(path, RecycleStatus.Failed, Describe(hrDelete))
                    : psiNewlyCreated is not null
                        ? new RecycleOutcome(path, RecycleStatus.Recycled)
                        : new RecycleOutcome(path, RecycleStatus.DeletedPermanently, "Windows öğeyi Geri Dönüşüm Kutusu yerine kalıcı olarak sildi.");
                Completed[path] = outcome;
                itemDone?.Invoke(outcome);
            }

            return Continue();
        }

        internal static bool IsHeadedForRecycleBin(uint flags) => (flags & TsfDeleteRecycleIfPossible) != 0;

        /// <summary>S_OK, or E_ABORT once the user asked to stop.</summary>
        internal int Continue()
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                return 0;
            }

            Aborted = true;
            return ErrorAborted;
        }

        public int StartOperations() => Continue();

        public int FinishOperations(int hrResult) => 0;

        public int PreRenameItem(uint dwFlags, IShellItem psiItem, string pszNewName) => Continue();

        public int PostRenameItem(uint dwFlags, IShellItem psiItem, string pszNewName, int hrRename, IShellItem psiNewlyCreated) => Continue();

        public int PreMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string pszNewName) => Continue();

        public int PostMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string pszNewName, int hrMove, IShellItem psiNewlyCreated) => Continue();

        public int PreCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string pszNewName) => Continue();

        public int PostCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string pszNewName, int hrCopy, IShellItem psiNewlyCreated) => Continue();

        public int PreNewItem(uint dwFlags, IShellItem psiDestinationFolder, string pszNewName) => Continue();

        public int PostNewItem(uint dwFlags, IShellItem psiDestinationFolder, string pszNewName, string pszTemplateName, uint dwFileAttributes, int hrNew, IShellItem psiNewItem) => Continue();

        public int UpdateProgress(uint iWorkTotal, uint iWorkSoFar) => Continue();

        public int ResetTimer() => 0;

        public int PauseTimer() => 0;

        public int ResumeTimer() => 0;
    }
}
