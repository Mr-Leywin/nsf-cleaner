using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using NsfCleaner.Core.Drives;
using NsfCleaner.Core.Paths;
using Microsoft.Extensions.Logging;

namespace NsfCleaner.Core.Scanning;

/// <summary>
/// A running scan. Each volume gets its own work queue and worker threads (more for SSDs,
/// two for HDDs); volumes are scanned at the same time. Folders are the unit of work:
/// a worker lists one folder, streams its files to the observer and queues its subfolders.
/// </summary>
/// <remarks>
/// Junctions, symbolic links and mount points are listed but never followed, so nothing is
/// counted twice and link loops cannot trap the scan. Reparse folders that are not links
/// (OneDrive and other cloud folders) are ordinary folders and are entered. Folders that
/// cannot be read are recorded as errors and skipped.
/// </remarks>
public sealed class ScanSession : IDisposable
{
    private const int MaxRecordedErrors = 5000;
    private const int MaxLoggedErrors = 200;
    private const int CheckInterval = 4096;

    private readonly ScanRequest _request;
    private readonly IScanObserver? _observer;
    private readonly DriveDetector _drives;
    private readonly SystemPaths _systemPaths;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _cts;
    private readonly ManualResetEventSlim _gate = new(initialState: true);
    private readonly Lock _stateLock = new();
    private readonly Stopwatch _clock = new();
    private readonly ConcurrentQueue<ScanError> _errors = new();

    private ScanFilter _filter = null!;
    private long _files;
    private long _folders;
    private long _bytes;
    private long _errorCount;
    private long? _estimatedTotalBytes;
    private int _busyWorkers;
    private int _finalState = -1;
    private bool _pauseRequested;
    private bool _disposed;
    private string? _currentPath;
    private Exception? _fault;

    private ScanSession(
        ScanRequest request,
        IScanObserver? observer,
        DriveDetector drives,
        SystemPaths systemPaths,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        _request = request;
        _observer = observer;
        _drives = drives;
        _systemPaths = systemPaths;
        _logger = logger;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    }

    /// <summary>Completes with the result (also when cancelled); faults if the observer throws.</summary>
    public Task<ScanResult> Completion { get; private set; } = null!;

    public ScanState State
    {
        get
        {
            var final = Volatile.Read(ref _finalState);
            if (final >= 0)
            {
                return (ScanState)final;
            }

            if (_cts.IsCancellationRequested)
            {
                return ScanState.Cancelling;
            }

            if (Volatile.Read(ref _pauseRequested))
            {
                return Volatile.Read(ref _busyWorkers) == 0 ? ScanState.Paused : ScanState.Pausing;
            }

            return ScanState.Running;
        }
    }

    public ScanProgress GetProgress()
    {
        TimeSpan elapsed;
        lock (_stateLock)
        {
            elapsed = _clock.Elapsed;
        }

        return new ScanProgress(
            State,
            Interlocked.Read(ref _files),
            Interlocked.Read(ref _folders),
            Interlocked.Read(ref _bytes),
            Interlocked.Read(ref _errorCount),
            Volatile.Read(ref _currentPath),
            _estimatedTotalBytes,
            elapsed);
    }

    /// <summary>Workers finish the entries in hand and wait; <see cref="State"/> turns Paused once they have.</summary>
    public void Pause()
    {
        lock (_stateLock)
        {
            if (_pauseRequested || _disposed || Volatile.Read(ref _finalState) >= 0)
            {
                return;
            }

            Volatile.Write(ref _pauseRequested, true);
            _gate.Reset();
            _clock.Stop();
        }
    }

    public void Resume()
    {
        lock (_stateLock)
        {
            if (!_pauseRequested || _disposed)
            {
                return;
            }

            Volatile.Write(ref _pauseRequested, false);
            if (Volatile.Read(ref _finalState) < 0)
            {
                _clock.Start();
            }

            _gate.Set();
        }
    }

    /// <summary>Stops the scan; <see cref="Completion"/> still yields what was read so far.</summary>
    public void Cancel()
    {
        lock (_stateLock)
        {
            if (!_disposed)
            {
                _cts.Cancel();
            }
        }
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }

            _cts.Cancel();
            _disposed = true;
        }

        // Workers may still be winding down; release the handles once they are done.
        Completion.ContinueWith(
            _ =>
            {
                _cts.Dispose();
                _gate.Dispose();
            },
            TaskScheduler.Default);
    }

    internal static ScanSession Start(
        ScanRequest request,
        IScanObserver? observer,
        DriveDetector drives,
        SystemPaths systemPaths,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var session = new ScanSession(request, observer, drives, systemPaths, logger, cancellationToken);
        session._clock.Start();
        session.Completion = Task.Factory.StartNew(
            session.Run,
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        return session;
    }

    private ScanResult Run()
    {
        try
        {
            var result = Execute(_cts.Token);
            Volatile.Write(ref _finalState, (int)(result.WasCancelled ? ScanState.Cancelled : ScanState.Completed));
            return result;
        }
        catch
        {
            Volatile.Write(ref _finalState, (int)ScanState.Faulted);
            throw;
        }
        finally
        {
            lock (_stateLock)
            {
                _clock.Stop();
            }
        }
    }

    private ScanResult Execute(CancellationToken cancellationToken)
    {
        _filter = new ScanFilter(_request.Exclusions, _systemPaths.UserProfile);
        foreach (var rule in _filter.SkippedRules)
        {
            _logger.LogWarning("Exclusion rule {Id} ({Value}) could not be applied to the scan", rule.Id, rule.Value);
        }

        var results = new List<ScanRootResult>();
        var roots = PrepareRoots(results);

        var volumes = new List<VolumeQueue>();
        foreach (var group in roots.GroupBy(r => r.Drive.Root, StringComparer.OrdinalIgnoreCase))
        {
            var drive = group.First().Drive;
            var workers = Math.Clamp(_request.MaxDegreeOfParallelismPerVolume ?? ScanParallelism.ForMedia(drive.MediaKind), 1, 64);
            var volume = new VolumeQueue(drive, workers);
            foreach (var root in group.Where(r => !r.Tree.HasFlag(FolderFlags.Excluded)))
            {
                volume.Enqueue(new WorkItem(root.Tree, root.Path));
            }

            if (volume.Pending > 0)
            {
                volumes.Add(volume);
                _logger.LogInformation(
                    "Scanning {Volume} ({Media}, {Bus}) with {Workers} workers",
                    drive.Root,
                    drive.MediaKind,
                    drive.BusKind,
                    workers);
            }
        }

        var allVolumeRoots = roots.Count > 0 && roots.All(r => r.Path.Length == r.Drive.Root.Length && !r.Tree.HasFlag(FolderFlags.Excluded));
        _estimatedTotalBytes = allVolumeRoots ? roots.Sum(r => r.Drive.UsedBytes) : null;

        var workerTasks = new List<Task>();
        foreach (var volume in volumes)
        {
            for (var i = 0; i < volume.Workers; i++)
            {
                workerTasks.Add(Task.Factory.StartNew(
                    () => RunWorker(volume, cancellationToken),
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default));
            }
        }

        Task.WaitAll(workerTasks);

        if (_fault is not null)
        {
            _logger.LogError(_fault, "Scan stopped by an unexpected error");
            ExceptionDispatchInfo.Throw(_fault);
        }

        var cancelled = cancellationToken.IsCancellationRequested;
        if (cancelled)
        {
            foreach (var volume in volumes)
            {
                while (volume.Queue.Reader.TryRead(out var item))
                {
                    item.Node.Flags |= FolderFlags.NotScanned;
                }
            }
        }

        foreach (var root in roots)
        {
            root.Tree.ComputeTotals();
            results.Add(new ScanRootResult
            {
                RequestedPath = root.RequestedPath,
                Path = root.Path,
                Tree = root.Tree,
                Drive = root.Drive,
                EnclosingGitRepository = root.EnclosingGitRepository,
            });
        }

        var trees = roots.Select(r => r.Tree).ToList();
        var result = new ScanResult
        {
            Roots = results,
            FileCount = trees.Sum(t => t.TotalFileCount),
            FolderCount = trees.Sum(t => t.TotalFolderCount + 1),
            TotalBytes = trees.Sum(t => t.TotalSize),
            Errors = [.. _errors],
            ErrorCount = Interlocked.Read(ref _errorCount),
            WasCancelled = cancelled,
            Duration = _clock.Elapsed,
        };

        if (result.ErrorCount > MaxLoggedErrors)
        {
            _logger.LogInformation("{Count} more unreadable locations were not logged individually", result.ErrorCount - MaxLoggedErrors);
        }

        _logger.LogInformation(
            "Scan {Outcome}: {Files} files, {Folders} folders, {Bytes} bytes, {Errors} errors in {Duration}",
            cancelled ? "cancelled" : "completed",
            result.FileCount,
            result.FolderCount,
            result.TotalBytes,
            result.ErrorCount,
            result.Duration);

        return result;
    }

    /// <summary>Validates, canonicalises and de-duplicates the requested roots.</summary>
    private List<PreparedRoot> PrepareRoots(List<ScanRootResult> rejected)
    {
        var candidates = new List<(string Requested, string Path, DriveDescriptor Drive)>();

        foreach (var requested in _request.Roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var (path, drive, error) = ValidateRoot(requested);
            if (error is not null)
            {
                rejected.Add(new ScanRootResult { RequestedPath = requested, Path = path, Drive = drive, Error = error });
                RecordError(error);
                continue;
            }

            candidates.Add((requested, path!, drive!));
        }

        // A root inside another root is already covered by it.
        var accepted = new List<PreparedRoot>();
        var gitLocator = _filter.CreateGitLocator();
        foreach (var candidate in candidates.OrderBy(c => c.Path.Length))
        {
            if (accepted.Any(a => PathComparison.IsSameOrUnder(candidate.Path, a.Path)))
            {
                continue;
            }

            var flags = FolderFlags.None;
            string? enclosingRepository = null;
            var repository = gitLocator.FindRepositoryRoot(candidate.Path);
            if (repository is not null)
            {
                flags |= FolderFlags.InGitRepository;
                if (PathComparison.AreEqual(repository, candidate.Path))
                {
                    flags |= FolderFlags.GitRepository;
                }
                else
                {
                    enclosingRepository = repository;
                }

                if (_filter.SkipsGitRepositories)
                {
                    flags |= FolderFlags.Excluded;
                }
            }

            if (_filter.ShouldSkipDirectory(candidate.Path))
            {
                flags |= FolderFlags.Excluded;
            }

            var tree = FolderNode.CreateRoot(candidate.Path, flags, GetLastWriteTimeUtc(candidate.Path));
            accepted.Add(new PreparedRoot(candidate.Requested, candidate.Path, candidate.Drive, tree, enclosingRepository));
        }

        return accepted;
    }

    private (string? Path, DriveDescriptor? Drive, ScanError? Error) ValidateRoot(string requested)
    {
        if (!PathNormalizer.TryNormalize(requested, out var normalized, out _))
        {
            return (null, null, new ScanError(requested, ScanErrorKind.Unsupported, "Geçersiz yol."));
        }

        if (PathNormalizer.IsUnc(normalized))
        {
            return (normalized, null, new ScanError(normalized, ScanErrorKind.Unsupported, "Ağ konumları taranmaz."));
        }

        var drive = _drives.GetDrive(normalized);
        if (drive is null)
        {
            return (normalized, null, new ScanError(normalized, ScanErrorKind.NotFound, "Sürücü bulunamadı veya hazır değil."));
        }

        if (drive.DriveType == DriveType.Network)
        {
            return (normalized, drive, new ScanError(normalized, ScanErrorKind.Unsupported, "Ağ sürücüleri taranmaz."));
        }

        string expanded;
        try
        {
            expanded = PathResolver.ExpandShortNames(normalized);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (normalized, drive, ToError(normalized, ex));
        }

        // Scan the real location, so every path in the tree is canonical (no junction on the way).
        var resolved = PathResolver.Resolve(expanded);
        switch (resolved.Status)
        {
            case ResolveStatus.NotFound:
                return (expanded, drive, new ScanError(expanded, ScanErrorKind.NotFound, "Klasör bulunamadı."));
            case ResolveStatus.Failed:
                return (expanded, drive, new ScanError(expanded, ScanErrorKind.AccessDenied, "Klasöre erişilemedi."));
        }

        if (!resolved.IsDirectory || resolved.FinalPath is null)
        {
            return (expanded, drive, new ScanError(expanded, ScanErrorKind.Unsupported, "Bu bir klasör değil."));
        }

        var path = resolved.FinalPath;
        if (!PathComparison.IsSameOrUnder(path, drive.Root))
        {
            drive = _drives.GetDrive(path);
            if (drive is null || drive.DriveType == DriveType.Network)
            {
                return (path, drive, new ScanError(path, ScanErrorKind.Unsupported, "Bağlantının hedefi taranabilir bir sürücüde değil."));
            }
        }

        return (path, drive, null);
    }

    private void RunWorker(VolumeQueue volume, CancellationToken cancellationToken)
    {
        var entries = new List<RawEntry>(256);
        var subfolders = new List<WorkItem>(64);
        var reader = volume.Queue.Reader;

        try
        {
            while (true)
            {
                if (!reader.TryRead(out var item))
                {
                    var wait = reader.WaitToReadAsync(cancellationToken);
                    var more = wait.IsCompletedSuccessfully ? wait.Result : wait.AsTask().GetAwaiter().GetResult();
                    if (!more)
                    {
                        return; // every folder of this volume is done
                    }

                    continue;
                }

                Interlocked.Increment(ref _busyWorkers);
                try
                {
                    ScanFolder(item, volume, entries, subfolders, cancellationToken);
                }
                finally
                {
                    Interlocked.Decrement(ref _busyWorkers);
                    volume.CompleteOne();
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled: queued folders are marked as not scanned afterwards.
        }
        catch (Exception ex)
        {
            Interlocked.CompareExchange(ref _fault, ex, null);
            _cts.Cancel();
        }
    }

    private void ScanFolder(WorkItem item, VolumeQueue volume, List<RawEntry> entries, List<WorkItem> subfolders, CancellationToken cancellationToken)
    {
        var node = item.Node;
        var path = item.Path;

        try
        {
            WaitWhilePaused(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            node.Flags |= FolderFlags.NotScanned;
            throw;
        }

        Volatile.Write(ref _currentPath, path);
        entries.Clear();
        subfolders.Clear();

        // 1. Read the listing.
        var hasGitMarker = false;
        var directoryCount = 0;
        int error;
        try
        {
            using var enumerator = new DirectoryEntryEnumerator(ToEnumerationPath(path), DirectoryEntryEnumerator.Options);
            while (enumerator.MoveNext())
            {
                var entry = enumerator.Current;
                entries.Add(entry);
                directoryCount += entry.IsDirectory ? 1 : 0;
                hasGitMarker |= entry.Name.Equals(".git", StringComparison.OrdinalIgnoreCase);
                if (entries.Count % CheckInterval == 0)
                {
                    WaitWhilePaused(cancellationToken);
                }
            }

            error = enumerator.ErrorCode;
        }
        catch (OperationCanceledException)
        {
            node.Flags |= FolderFlags.NotScanned;
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = 0;
            node.Flags |= entries.Count == 0 ? FolderFlags.Inaccessible : FolderFlags.Incomplete;
            RecordError(ToError(path, ex));
        }

        if (error != 0)
        {
            node.Flags |= entries.Count == 0 ? FolderFlags.Inaccessible : FolderFlags.Incomplete;
            RecordError(ToError(path, error));
        }

        Interlocked.Increment(ref _folders);

        // 2. Git context, recognised from the listing itself.
        if (hasGitMarker && !_filter.IsIgnoredGitRoot(path))
        {
            node.Flags |= FolderFlags.GitRepository | FolderFlags.InGitRepository;
            if (_filter.SkipsGitRepositories)
            {
                node.Flags |= FolderFlags.Excluded;
                return;
            }
        }

        // 3. Subfolders: links are listed but not followed.
        var childFlags = node.Flags & FolderFlags.InGitRepository;
        var children = new FolderNode[directoryCount];
        var childIndex = 0;
        foreach (var entry in entries)
        {
            if (!entry.IsDirectory)
            {
                continue;
            }

            var childPath = Path.Join(path, entry.Name);
            var flags = childFlags;
            if (entry.IsReparsePoint && IsLink(childPath))
            {
                flags |= FolderFlags.Link;
            }
            else if (_filter.ShouldSkipDirectory(childPath))
            {
                flags |= FolderFlags.Excluded;
            }

            var child = new FolderNode(entry.Name, node, flags, entry.LastWriteTimeUtc);
            children[childIndex++] = child;
            if ((flags & (FolderFlags.Link | FolderFlags.Excluded)) == 0)
            {
                subfolders.Add(new WorkItem(child, childPath));
            }
        }

        if (directoryCount > 0)
        {
            node.SetChildren(children);
        }

        // 4. Files: summarised here, streamed to the observer.
        long ownSize = 0, batchBytes = 0;
        int ownFiles = 0, batchFiles = 0, processed = 0;
        var latestWrite = default(DateTime);
        try
        {
            foreach (var entry in entries)
            {
                if (entry.IsDirectory)
                {
                    continue;
                }

                if (++processed % CheckInterval == 0)
                {
                    Interlocked.Add(ref _files, batchFiles);
                    Interlocked.Add(ref _bytes, batchBytes);
                    batchFiles = 0;
                    batchBytes = 0;
                    WaitWhilePaused(cancellationToken);
                }

                if (_filter.NeedsFileChecks && _filter.ShouldSkipFile(Path.Join(path, entry.Name)))
                {
                    continue;
                }

                var file = new ScannedFile(
                    node,
                    path,
                    entry.Name,
                    entry.Length,
                    entry.Attributes,
                    entry.CreationTimeUtc,
                    entry.LastWriteTimeUtc,
                    entry.LastAccessTimeUtc);

                _observer?.OnFile(in file);
                ownSize += file.SizeOnDisk;
                if (entry.LastWriteTimeUtc > latestWrite)
                {
                    latestWrite = entry.LastWriteTimeUtc;
                }

                batchBytes += file.SizeOnDisk;
                ownFiles++;
                batchFiles++;
            }
        }
        catch (OperationCanceledException)
        {
            node.Flags |= FolderFlags.Incomplete;
            foreach (var pending in subfolders)
            {
                pending.Node.Flags |= FolderFlags.NotScanned;
            }

            throw;
        }
        finally
        {
            node.OwnSize = ownSize;
            node.OwnFileCount = ownFiles;
            node.OwnLatestFileWriteUtc = latestWrite;
            Interlocked.Add(ref _files, batchFiles);
            Interlocked.Add(ref _bytes, batchBytes);
        }

        // 5. Queue the subfolders.
        foreach (var subfolder in subfolders)
        {
            volume.Enqueue(subfolder);
        }
    }

    /// <summary>Blocks while paused; the caller must be counted in <see cref="_busyWorkers"/>.</summary>
    private void WaitWhilePaused(CancellationToken cancellationToken)
    {
        while (!_gate.IsSet)
        {
            Interlocked.Decrement(ref _busyWorkers);
            try
            {
                _gate.Wait(cancellationToken);
            }
            finally
            {
                Interlocked.Increment(ref _busyWorkers);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Junction, symbolic link or mount point? Cloud folders (OneDrive) are not links.</summary>
    private static bool IsLink(string path) =>
        PathResolver.IsLink(path, isDirectory: true) ?? true; // cannot tell: never follow

    /// <summary>
    /// The <c>\\?\</c> form skips Win32 path normalisation, so names ending in a dot or a space
    /// and paths beyond MAX_PATH are listed as they are.
    /// </summary>
    private static string ToEnumerationPath(string path) =>
        Path.GetPathRoot(path)?.Length == path.Length ? path : PathResolver.ToExtendedPath(path);

    private static DateTime GetLastWriteTimeUtc(string path)
    {
        try
        {
            return Directory.GetLastWriteTimeUtc(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return default;
        }
    }

    private void RecordError(ScanError error)
    {
        var count = Interlocked.Increment(ref _errorCount);
        if (count <= MaxRecordedErrors)
        {
            _errors.Enqueue(error);
        }

        if (count <= MaxLoggedErrors)
        {
            _logger.LogInformation("Skipped {Path} ({Kind}): {Message}", error.Path, error.Kind, error.Message);
        }
    }

    private static ScanError ToError(string path, int win32Error)
    {
        var kind = win32Error switch
        {
            5 => ScanErrorKind.AccessDenied,                // ERROR_ACCESS_DENIED
            2 or 3 or 267 => ScanErrorKind.NotFound,        // FILE/PATH_NOT_FOUND, DIRECTORY (replaced by a file)
            206 => ScanErrorKind.PathTooLong,               // ERROR_FILENAME_EXCED_RANGE
            _ => ScanErrorKind.IoError,
        };

        return new ScanError(path, kind, new Win32Exception(win32Error).Message);
    }

    private static ScanError ToError(string path, Exception exception) => new(
        path,
        exception switch
        {
            UnauthorizedAccessException => ScanErrorKind.AccessDenied,
            PathTooLongException => ScanErrorKind.PathTooLong,
            DirectoryNotFoundException or FileNotFoundException => ScanErrorKind.NotFound,
            _ => ScanErrorKind.IoError,
        },
        exception.Message);

    private readonly record struct WorkItem(FolderNode Node, string Path);

    private sealed record PreparedRoot(string RequestedPath, string Path, DriveDescriptor Drive, FolderNode Tree, string? EnclosingGitRepository);

    /// <summary>Work queue of one volume; completes itself when the last folder is done.</summary>
    private sealed class VolumeQueue(DriveDescriptor drive, int workers)
    {
        private int _pending;

        public DriveDescriptor Drive { get; } = drive;

        public int Workers { get; } = workers;

        public Channel<WorkItem> Queue { get; } = Channel.CreateUnbounded<WorkItem>(new UnboundedChannelOptions
        {
            SingleReader = false,
            SingleWriter = false,
        });

        public int Pending => Volatile.Read(ref _pending);

        public void Enqueue(WorkItem item)
        {
            Interlocked.Increment(ref _pending);
            Queue.Writer.TryWrite(item);
        }

        public void CompleteOne()
        {
            if (Interlocked.Decrement(ref _pending) == 0)
            {
                Queue.Writer.TryComplete();
            }
        }
    }
}
