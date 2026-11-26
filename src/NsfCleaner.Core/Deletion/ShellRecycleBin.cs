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
}

public readonly record struct RecycleOutcome(string Path, RecycleStatus Status, string? Error = null);

/// <summary>The Windows Recycle Bin.</summary>
public interface IShellRecycleBin
{
    /// <summary>
    /// Moves items to the Recycle Bin. Never deletes permanently on its own: an item Windows
    /// would not recycle (no Recycle Bin on the drive, too large...) is refused and reported.
    /// </summary>
    IReadOnlyList<RecycleOutcome> Recycle(IReadOnlyList<string> paths);

    /// <summary>Empties the Recycle Bin of a volume. Returns <c>null</c> on success, otherwise the error.</summary>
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

    public IReadOnlyList<RecycleOutcome> Recycle(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var outcomes = new List<RecycleOutcome>(paths.Count);
        foreach (var batch in paths.Chunk(BatchSize))
        {
            outcomes.AddRange(RunOnStaThread(() => RecycleBatch(batch)));
        }

        return outcomes;
    }

    public string? Empty(string volumeRoot)
    {
        var result = RunOnStaThread(() => SHEmptyRecycleBinW(OwnerWindow, volumeRoot, SherbNoConfirmation | SherbNoProgressUi | SherbNoSound));
        return result >= 0 || result == RecycleBinAlreadyEmpty ? null : Marshal.GetExceptionForHR(result)?.Message ?? $"0x{result:X8}";
    }

    private List<RecycleOutcome> RecycleBatch(string[] paths)
    {
        var outcomes = new Dictionary<string, RecycleOutcome>(StringComparer.OrdinalIgnoreCase);
        var pending = paths.ToList();

        // A refused item cancels the rest of its operation, so the remainder is retried without it.
        while (pending.Count > 0)
        {
            var sink = new RecycleSink();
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
        result >= 0 ? "Windows öğeyi işlemedi." : Marshal.GetExceptionForHR(result)?.Message ?? $"0x{result:X8}";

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

    /// <summary>Vetoes any delete that would not go to the Recycle Bin and records each outcome.</summary>
    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    internal sealed class RecycleSink : IFileOperationProgressSink
    {
        public HashSet<string> Refused { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, RecycleOutcome> Completed { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int PreDeleteItem(uint dwFlags, IShellItem psiItem)
        {
            if (IsHeadedForRecycleBin(dwFlags))
            {
                return 0;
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
                Completed[path] = hrDelete < 0
                    ? new RecycleOutcome(path, RecycleStatus.Failed, Describe(hrDelete))
                    : psiNewlyCreated is not null
                        ? new RecycleOutcome(path, RecycleStatus.Recycled)
                        : new RecycleOutcome(path, RecycleStatus.DeletedPermanently, "Windows öğeyi Geri Dönüşüm Kutusu yerine kalıcı olarak sildi.");
            }

            return 0;
        }

        internal static bool IsHeadedForRecycleBin(uint flags) => (flags & TsfDeleteRecycleIfPossible) != 0;

        public int StartOperations() => 0;

        public int FinishOperations(int hrResult) => 0;

        public int PreRenameItem(uint dwFlags, IShellItem psiItem, string pszNewName) => 0;

        public int PostRenameItem(uint dwFlags, IShellItem psiItem, string pszNewName, int hrRename, IShellItem psiNewlyCreated) => 0;

        public int PreMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string pszNewName) => 0;

        public int PostMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string pszNewName, int hrMove, IShellItem psiNewlyCreated) => 0;

        public int PreCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string pszNewName) => 0;

        public int PostCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string pszNewName, int hrCopy, IShellItem psiNewlyCreated) => 0;

        public int PreNewItem(uint dwFlags, IShellItem psiDestinationFolder, string pszNewName) => 0;

        public int PostNewItem(uint dwFlags, IShellItem psiDestinationFolder, string pszNewName, string pszTemplateName, uint dwFileAttributes, int hrNew, IShellItem psiNewItem) => 0;

        public int UpdateProgress(uint iWorkTotal, uint iWorkSoFar) => 0;

        public int ResetTimer() => 0;

        public int PauseTimer() => 0;

        public int ResumeTimer() => 0;
    }
}
