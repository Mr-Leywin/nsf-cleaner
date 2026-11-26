using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.Logging;
using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Config;
using NsfCleaner.Core.Exclusions;
using NsfCleaner.Core.Models;
using NsfCleaner.Core.Paths;
using NsfCleaner.Core.Protection;
using static NsfCleaner.Core.Paths.PathComparison;

namespace NsfCleaner.Core.Deletion;

/// <summary>
/// Carries out a cleanup. Every item is checked again right before it is touched: the deep
/// Level 4 check (links followed, folder contents inspected), the current exclusions, and
/// whether it still is what the analysis saw. Only the canonical path from that check is
/// deleted. Everything that happens is written to an audit log first-hand; without a log, nothing
/// is deleted.
/// </summary>
public sealed class CleanupExecutor(
    SystemPaths paths,
    AppPaths appPaths,
    ProtectionGuard guard,
    IShellRecycleBin recycleBin,
    IRecycleBinInfo recycleBinInfo,
    IRecycleBinStorage recycleBinStorage,
    TimeProvider time,
    ILogger<CleanupExecutor> logger)
{
    private readonly SystemPaths _paths = paths;
    private readonly AppPaths _appPaths = appPaths;
    private readonly ProtectionGuard _guard = guard;
    private readonly IShellRecycleBin _recycleBin = recycleBin;
    private readonly IRecycleBinInfo _recycleBinInfo = recycleBinInfo;
    private readonly IRecycleBinStorage _recycleBinStorage = recycleBinStorage;
    private readonly TimeProvider _time = time;
    private readonly ILogger _logger = logger;

    /// <summary>Numbers in the Turkish reasons ("1.234 öğe") whatever the system language.</summary>
    private static readonly System.Globalization.CultureInfo Turkish = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");

    public async Task<CleanupResult> ExecuteAsync(
        CleanupRequest request,
        AppSettings settings,
        IProgress<CleanupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(settings);
        return await Task.Run(() => Execute(request, settings, progress, cancellationToken), CancellationToken.None).ConfigureAwait(false);
    }

    private CleanupResult Execute(CleanupRequest request, AppSettings settings, IProgress<CleanupProgress>? progress, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        var run = new Run(this, request, settings, progress, cancellationToken);

        // The Recycle Bin is emptied first, so what this run recycles stays recoverable.
        var items = request.Items
            .DistinctBy(i => (i.Kind, i.Path.ToUpperInvariant(), i.RuleId))
            .OrderBy(i => i.Kind == CandidateKind.RecycleBin ? 0 : 1)
            .ToList();

        var sessionId = Guid.NewGuid().ToString("N");
        AuditLog? log = null;
        try
        {
            log = AuditLog.Create(_appPaths.HistoryDirectory, _time.GetUtcNow(), sessionId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Audit log could not be created");
            if (!request.DryRun)
            {
                var reason = $"Denetim kaydı oluşturulamadı, hiçbir şey silinmedi: {ex.Message}";
                return new CleanupResult
                {
                    Items = items.Select(i => Skipped(i, reason)).ToList(),
                    Duration = clock.Elapsed,
                };
            }
        }

        using (log)
        {
            log?.Append(new AuditRecord
            {
                Type = "session",
                Time = _time.GetUtcNow(),
                SessionId = sessionId,
                DryRun = request.DryRun,
                Mode = request.Mode,
                DeleteCachesPermanently = request.DeleteCachesPermanently,
                AppVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3),
                ItemCount = items.Count,
            });

            var results = new List<CleanupItemResult>();
            var cancelled = false;
            long bytes = 0;
            foreach (var item in items)
            {
                run.Current = new CleanupProgress(results.Count, items.Count, bytes, item.Path)
                {
                    Item = item,
                    Method = run.MethodOf(item),
                    ItemTotalBytes = item.Size > 0 ? item.Size : null,
                };
                progress?.Report(run.Current);
                if (cancellationToken.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }

                CleanupItemResult result;
                try
                {
                    result = run.Process(item);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    result = new CleanupItemResult { Candidate = item, Outcome = CleanupOutcome.Skipped, Reason = "İptal edildi.", Interrupted = true };
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
                {
                    _logger.LogWarning(ex, "Cleaning {Path} failed", item.Path);
                    result = new CleanupItemResult { Candidate = item, Outcome = CleanupOutcome.Failed, Reason = FileDeleter.Describe(ex) };
                }

                // Stopped inside the item: what was done is recorded below, nothing further starts.
                cancelled |= result.Interrupted;
                results.Add(result);
                bytes += result.Bytes;

                try
                {
                    var lifted = run.LiftedFor(item.Path);
                    log?.Append(ItemRecord(result) with { LiftedLocks = lifted.Count == 0 ? null : lifted });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // No record, no further deletions.
                    _logger.LogError(ex, "Audit log could not be written; stopping");
                    cancelled = true;
                    break;
                }

                if (cancelled)
                {
                    break;
                }
            }

            progress?.Report(new CleanupProgress(results.Count, items.Count, bytes, null));

            try
            {
                log?.Append(new AuditRecord
                {
                    Type = "summary",
                    Time = _time.GetUtcNow(),
                    Cancelled = cancelled,
                    TotalBytes = bytes,
                    Outcomes = results.GroupBy(r => r.Outcome).ToDictionary(g => g.Key, g => g.Count()),
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogError(ex, "Audit summary could not be written");
            }

            _logger.LogInformation(
                "Cleanup {Mode}{DryRun}: {Count} items, {Bytes} bytes, cancelled: {Cancelled}",
                request.Mode,
                request.DryRun ? " (dry run)" : string.Empty,
                results.Count,
                bytes,
                cancelled);

            return new CleanupResult
            {
                Items = results,
                DryRun = request.DryRun,
                Cancelled = cancelled,
                Duration = clock.Elapsed,
                AuditLogPath = log?.FilePath,
            };
        }
    }

    private static AuditRecord ItemRecord(CleanupItemResult result) => new()
    {
        Type = "item",
        Time = DateTimeOffset.UtcNow,
        Path = result.Candidate.Path,
        Kind = result.Candidate.Kind,
        Category = result.Candidate.Category,
        Level = result.Candidate.Level,
        Outcome = result.Outcome,
        Method = result.Method,
        Bytes = result.Bytes,
        Files = result.Files,
        Reason = result.Reason,
        FailureCount = result.Failures.Count == 0 ? null : result.Failures.Count,
        Failures = result.Failures.Count == 0 ? null : result.Failures.Take(AuditLog.MaxFailuresPerItem).ToList(),
    };

    private static CleanupItemResult Skipped(CleanupCandidate item, string reason) =>
        new() { Candidate = item, Outcome = CleanupOutcome.Skipped, Reason = reason };

    /// <summary>State of one execution.</summary>
    private sealed class Run
    {
        private readonly CleanupExecutor _owner;
        private readonly CleanupRequest _request;
        private readonly IProgress<CleanupProgress>? _progress;
        private readonly CancellationToken _cancellationToken;
        private readonly ExclusionEvaluator _exclusions;
        private readonly DateTime _now;
        private readonly HashSet<string> _plannedDuplicates;
        private readonly HashSet<string> _keptCopies;
        private readonly ILookup<string, string> _lifted;

        public Run(CleanupExecutor owner, CleanupRequest request, AppSettings settings, IProgress<CleanupProgress>? progress, CancellationToken cancellationToken)
        {
            _owner = owner;
            _request = request;
            _progress = progress;
            _cancellationToken = cancellationToken;
            _now = owner._time.GetUtcNow().UtcDateTime;

            // Current exclusions: the user may have unlocked or locked something since the analysis.
            _exclusions = new ExclusionEvaluator(
                settings.Exclusions.ComposeWith(BuiltInExclusions.Create(owner._paths)),
                new GitRepositoryLocator([owner._paths.UserProfile]));

            _lifted = request.UnlockedItems.ToLookup(o => o.Path, o => o.RuleId, Comparer);

            _plannedDuplicates = request.Items
                .Where(i => i.Category == CleanupCategory.Duplicates)
                .Select(i => i.Path)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            // Selecting every copy of a group never removes the last one: the suggested keeper stays.
            _keptCopies = request.DuplicateGroups
                .Where(g => g.Files.All(f => _plannedDuplicates.Contains(f.Path)))
                .SelectMany(g => g.Files.Where(f => f.IsSuggestedKeeper))
                .Select(f => f.Path)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>The item being worked on (what progress inside it is reported against).</summary>
        public CleanupProgress? Current { get; set; }

        /// <summary>Rules whose lock the user lifted for exactly this path.</summary>
        public IReadOnlyList<string> LiftedFor(string path) => _lifted.Contains(path) ? [.. _lifted[path]] : [];

        public DeletionMethod MethodOf(CleanupCandidate item) =>
            _request.DryRun ? DeletionMethod.None
            : item.Kind == CandidateKind.RecycleBin ? DeletionMethod.EmptyRecycleBin
            : Permanent(item) ? DeletionMethod.Permanent
            : DeletionMethod.RecycleBin;

        private bool Permanent(CleanupCandidate item) =>
            _request.Mode == DeleteMode.Permanent || (_request.DeleteCachesPermanently && item.Level <= RiskLevel.Regenerable);

        /// <summary>Passes what was removed inside the current item on to the progress report.</summary>
        private ItemProgress Track(long? totalBytes = null)
        {
            var current = Current;
            return new ItemProgress(_progress is null || current is null
                ? null
                : (files, bytes) => _progress.Report(current with
                {
                    ItemFiles = files,
                    ItemBytes = bytes,
                    ItemTotalBytes = totalBytes ?? current.ItemTotalBytes,
                }));
        }

        public CleanupItemResult Process(CleanupCandidate item)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (item.Kind != CandidateKind.RecycleBin && !RoundTrips(item.Path))
            {
                return Skipped(item, "Bu ad güvenle işlenemiyor (sonu nokta veya boşlukla bitiyor).");
            }

            return item.Kind switch
            {
                CandidateKind.RecycleBin => EmptyRecycleBin(item),
                CandidateKind.File => CleanFile(item),
                CandidateKind.Folder => CleanFolder(item),
                CandidateKind.FolderContents => CleanContents(item),
                _ => Skipped(item, "Bilinmeyen öğe türü."),
            };
        }

        private CleanupItemResult EmptyRecycleBin(CleanupCandidate item)
        {
            if (_owner._recycleBinInfo.Query(item.Path) is not { } bin)
            {
                return Skipped(item, "Geri Dönüşüm Kutusu sorgulanamadı.");
            }

            if (bin.Items == 0)
            {
                return Skipped(item, "Geri Dönüşüm Kutusu zaten boş.");
            }

            if (_request.DryRun)
            {
                return Done(item, CleanupOutcome.WouldClean, DeletionMethod.EmptyRecycleBin, bin.Size, bin.Items);
            }

            var folder = _owner._recycleBinStorage.UserBinFolder(item.Path);
            if (folder is null)
            {
                // No folder of its own to work through (rare): the shell empties it in one call.
                _owner._logger.LogInformation("Emptying the Recycle Bin of {Root} through the shell: {Items} items, {Bytes} bytes", item.Path, bin.Items, bin.Size);
                var error = _owner._recycleBin.Empty(item.Path);
                return error is null
                    ? Done(item, CleanupOutcome.Deleted, DeletionMethod.EmptyRecycleBin, bin.Size, bin.Items)
                    : new CleanupItemResult { Candidate = item, Outcome = CleanupOutcome.Failed, Method = DeletionMethod.EmptyRecycleBin, Reason = error };
            }

            _owner._logger.LogInformation("Emptying the Recycle Bin of {Root} item by item: {Items} items, {Bytes} bytes", item.Path, bin.Items, bin.Size);
            var emptied = RecycleBinFolder.Empty(folder, _cancellationToken, Track(bin.Size));
            _owner._recycleBinStorage.Changed(item.Path);
            _owner._logger.LogInformation(
                "Recycle Bin of {Root}: {Removed} items removed, {Left} left, {Bytes} bytes freed, {Failures} failures, stopped: {Stopped}",
                item.Path, emptied.ItemsRemoved, emptied.ItemsLeft, emptied.Bytes, emptied.Failures.Count, emptied.Cancelled);

            if (emptied.Cancelled)
            {
                return new CleanupItemResult
                {
                    Candidate = item,
                    Outcome = emptied.ItemsRemoved > 0 || emptied.Bytes > 0 ? CleanupOutcome.PartiallyCleaned : CleanupOutcome.Skipped,
                    Method = DeletionMethod.EmptyRecycleBin,
                    Bytes = emptied.Bytes,
                    Files = emptied.Files,
                    Failures = emptied.Failures,
                    Reason = string.Create(Turkish, $"Durduruldu: {emptied.ItemsRemoved:N0} öğe silindi, {emptied.ItemsLeft:N0} öğe kutuda duruyor."),
                    Interrupted = true,
                };
            }

            if (emptied.Failures.Count > 0 || emptied.ItemsLeft > 0)
            {
                var first = emptied.Failures.FirstOrDefault()?.Reason ?? "Bazı öğeler silinemedi.";
                return new CleanupItemResult
                {
                    Candidate = item,
                    Outcome = emptied.ItemsRemoved > 0 || emptied.Bytes > 0 ? CleanupOutcome.PartiallyCleaned : CleanupOutcome.Failed,
                    Method = DeletionMethod.EmptyRecycleBin,
                    Bytes = emptied.Bytes,
                    Files = emptied.Files,
                    Failures = emptied.Failures,
                    Reason = string.Create(Turkish, $"{emptied.ItemsLeft:N0} öğe kutuda kaldı: {first}"),
                };
            }

            return Done(item, CleanupOutcome.Deleted, DeletionMethod.EmptyRecycleBin, emptied.Bytes, emptied.Files);
        }

        private CleanupItemResult CleanFile(CleanupCandidate item)
        {
            var verdict = _owner._guard.EvaluateForDeletion(item.Path, _cancellationToken);
            if (verdict.IsProtected)
            {
                return Skipped(item, $"Korunuyor: {ProtectionReasonText.Describe(verdict.Reason)}.");
            }

            var path = verdict.CanonicalPath!;
            if (LockReason(item, path, isDirectory: false) is { } locked)
            {
                return Skipped(item, locked);
            }

            var info = new FileInfo(PathResolver.ToExtendedPath(path));
            if (!info.Exists)
            {
                return Skipped(item, "Artık yok.");
            }

            if (item.Level == RiskLevel.Review && item.LastWriteTimeUtc is { } seen && info.LastWriteTimeUtc != seen)
            {
                return Skipped(item, "Analizden sonra değişti; yeniden taranmalı.");
            }

            if (item.Category == CleanupCategory.BrokenShortcuts
                && (ShortcutReader.TryReadLocalTarget(path) is not { } target || File.Exists(target) || Directory.Exists(target)))
            {
                return Skipped(item, "Kısayol artık bozuk değil.");
            }

            if (item.Category == CleanupCategory.Duplicates && DuplicateObjection(item, path) is { } objection)
            {
                return Skipped(item, objection);
            }

            if (_request.DryRun)
            {
                return Done(item, CleanupOutcome.WouldClean, Permanent(item) ? DeletionMethod.Permanent : DeletionMethod.RecycleBin, info.Length, 1);
            }

            if (Permanent(item))
            {
                var failures = new List<CleanupFailure>();
                return FileDeleter.Try(path, () => FileDeleter.DeleteFile(path), failures)
                    ? Done(item, CleanupOutcome.Deleted, DeletionMethod.Permanent, info.Length, 1)
                    : Failed(item, DeletionMethod.Permanent, failures);
            }

            return FromRecycle(item, _owner._recycleBin.Recycle([path], _cancellationToken)[0], info.Length, 1);
        }

        private CleanupItemResult CleanFolder(CleanupCandidate item)
        {
            var verdict = _owner._guard.EvaluateForDeletion(item.Path, _cancellationToken);
            if (verdict.IsProtected)
            {
                return Skipped(item, $"Korunuyor: {ProtectionReasonText.Describe(verdict.Reason)}.");
            }

            var path = verdict.CanonicalPath!;
            if (!Directory.Exists(PathResolver.ToExtendedPath(path)))
            {
                return Skipped(item, "Artık yok.");
            }

            if (PathResolver.IsLink(path, isDirectory: true) != false)
            {
                return Skipped(item, "Bu bir bağlantı (junction/symlink); hedefine dokunulmaz.");
            }

            if (LockReason(item, path, isDirectory: true) is { } locked)
            {
                return Skipped(item, locked);
            }

            var measure = FileDeleter.Measure(path, _cancellationToken);
            if (measure.ContainsGitRepository)
            {
                return Skipped(item, "İçinde bir Git deposu var.");
            }

            var method = Permanent(item) ? DeletionMethod.Permanent : DeletionMethod.RecycleBin;
            if (_request.DryRun)
            {
                return Done(item, CleanupOutcome.WouldClean, method, measure.Bytes, measure.Files);
            }

            if (method == DeletionMethod.RecycleBin)
            {
                return FromRecycle(item, _owner._recycleBin.Recycle([path], _cancellationToken)[0], measure.Bytes, measure.Files);
            }

            var tree = FileDeleter.DeleteTree(path, _cancellationToken, Track(measure.Bytes));
            return Summarise(item, method, tree.Files, tree.Bytes, tree.Failures, skippedReason: null, tree.Cancelled);
        }

        private CleanupItemResult CleanContents(CleanupCandidate item)
        {
            var root = item.Path;
            if (!Directory.Exists(PathResolver.ToExtendedPath(root)))
            {
                return Skipped(item, "Artık yok.");
            }

            var resolved = PathResolver.Resolve(root);
            if (PathResolver.IsLink(root, isDirectory: true) != false || resolved.FinalPath is null || !AreEqual(resolved.FinalPath, root))
            {
                return Skipped(item, "Klasöre bir bağlantı üzerinden ulaşılıyor; atlandı.");
            }

            var verdict = _owner._guard.EvaluateContentsOf(root);
            if (verdict.IsProtected)
            {
                return Skipped(item, $"Korunuyor: {ProtectionReasonText.Describe(verdict.Reason)}.");
            }

            if (_exclusions.Match(root, isDirectory: true) is { } rootLock)
            {
                return Skipped(item, LockText(rootLock));
            }

            var units = new List<(string Path, bool IsDirectory, long Bytes, long Files)>();
            var skipped = 0;
            var failures = new List<CleanupFailure>();
            if (item.Filter is null)
            {
                CollectTopLevel(root, units, ref skipped, failures);
            }
            else
            {
                CollectFiltered(root, item.Filter, units, ref skipped, failures);
            }

            var skippedReason = skipped == 0 ? null : $"{skipped} öğe korunduğu, kilitli olduğu ya da bir bağlantı olduğu için atlandı.";
            if (units.Count == 0)
            {
                return failures.Count == 0
                    ? Skipped(item, skippedReason ?? "Temizlenecek bir şey kalmadı.")
                    : Failed(item, DeletionMethod.None, failures);
            }

            var method = Permanent(item) ? DeletionMethod.Permanent : DeletionMethod.RecycleBin;
            if (_request.DryRun)
            {
                return Done(item, CleanupOutcome.WouldClean, method, units.Sum(u => u.Bytes), units.Sum(u => u.Files)) with { Reason = skippedReason };
            }

            long doneFiles = 0, doneBytes = 0;
            var interrupted = false;
            var emptied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var progress = Track(units.Sum(u => u.Bytes));
            if (method == DeletionMethod.RecycleBin)
            {
                var sizes = new Dictionary<string, (long Files, long Bytes)>(StringComparer.OrdinalIgnoreCase);
                foreach (var unit in units)
                {
                    sizes.TryAdd(unit.Path, (unit.Files, unit.Bytes));
                }

                var outcomes = _owner._recycleBin.Recycle(
                    units.Select(u => u.Path).ToList(),
                    _cancellationToken,
                    done =>
                    {
                        if (done.Status != RecycleStatus.Failed && sizes.TryGetValue(done.Path, out var size))
                        {
                            progress.Add(size.Files, size.Bytes);
                        }
                    });
                for (var i = 0; i < units.Count; i++)
                {
                    switch (outcomes[i].Status)
                    {
                        case RecycleStatus.Failed:
                            failures.Add(new CleanupFailure(units[i].Path, outcomes[i].Error ?? "Taşınamadı."));
                            continue;
                        case RecycleStatus.Cancelled:
                            interrupted = true;
                            continue;
                    }

                    doneFiles += units[i].Files;
                    doneBytes += units[i].Bytes;
                    emptied.Add(Path.GetDirectoryName(units[i].Path)!);
                }
            }
            else
            {
                foreach (var unit in units)
                {
                    if (_cancellationToken.IsCancellationRequested)
                    {
                        interrupted = true;
                        break;
                    }

                    if (unit.IsDirectory)
                    {
                        var tree = FileDeleter.DeleteTree(unit.Path, _cancellationToken, progress);
                        doneFiles += tree.Files;
                        doneBytes += tree.Bytes;
                        failures.AddRange(tree.Failures);
                        if (tree.Cancelled)
                        {
                            interrupted = true;
                            break;
                        }
                    }
                    else if (FileDeleter.Try(unit.Path, () => FileDeleter.DeleteFile(unit.Path), failures))
                    {
                        doneFiles += unit.Files;
                        doneBytes += unit.Bytes;
                        progress.Add(unit.Files, unit.Bytes);
                        emptied.Add(Path.GetDirectoryName(unit.Path)!);
                    }
                }
            }

            if (item.Filter is not null)
            {
                RemoveEmptiedFolders(root, emptied);
            }

            return Summarise(item, method, doneFiles, doneBytes, failures, skippedReason, interrupted);
        }

        /// <summary>Folder contents without a filter: each top-level entry is one unit (fewer, larger operations).</summary>
        private void CollectTopLevel(string root, List<(string, bool, long, long)> units, ref int skipped, List<CleanupFailure> failures)
        {
            foreach (var entry in FileDeleter.List(root, failures))
            {
                var path = Path.Join(root, entry.Name);
                if (entry.IsReparsePoint || !RoundTrips(path))
                {
                    skipped++;
                    continue;
                }

                if (entry.IsDirectory)
                {
                    if (_owner._guard.EvaluateForDeletion(path, _cancellationToken).IsProtected
                        || _exclusions.GetDeletionLock(path, isDirectory: true) is not null)
                    {
                        skipped++;
                        continue;
                    }

                    var measure = FileDeleter.Measure(path, _cancellationToken);
                    if (measure.ContainsGitRepository)
                    {
                        skipped++;
                        continue;
                    }

                    units.Add((path, true, measure.Bytes, measure.Files));
                }
                else if (_owner._guard.Evaluate(path).IsProtected || _exclusions.Match(path, isDirectory: false) is not null)
                {
                    skipped++;
                }
                else
                {
                    units.Add((path, false, entry.Length, 1));
                }
            }
        }

        /// <summary>Folder contents with a filter: matching files one by one, never through a link.</summary>
        private void CollectFiltered(string root, ContentFilter filter, List<(string, bool, long, long)> units, ref int skipped, List<CleanupFailure> failures)
        {
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.TryPop(out var folder))
            {
                _cancellationToken.ThrowIfCancellationRequested();
                foreach (var entry in FileDeleter.List(folder, failures))
                {
                    var path = Path.Join(folder, entry.Name);
                    if (entry.IsReparsePoint || !RoundTrips(path))
                    {
                        skipped++;
                        continue;
                    }

                    if (entry.IsDirectory)
                    {
                        if (filter.Recursive)
                        {
                            if (_owner._guard.Evaluate(path).IsProtected || _exclusions.Match(path, isDirectory: true) is not null)
                            {
                                skipped++;
                            }
                            else
                            {
                                pending.Push(path);
                            }
                        }

                        continue;
                    }

                    if (!filter.Matches(entry.Name, entry.LastWriteTimeUtc, _now))
                    {
                        continue;
                    }

                    if (_owner._guard.Evaluate(path).IsProtected || _exclusions.Match(path, isDirectory: false) is not null)
                    {
                        skipped++;
                        continue;
                    }

                    units.Add((path, false, entry.Length, 1));
                }
            }
        }

        /// <summary>Folders left empty by this cleanup are removed too (deepest first); others are kept.</summary>
        private static void RemoveEmptiedFolders(string root, HashSet<string> emptied)
        {
            var pending = new SortedSet<string>(emptied, Comparer<string>.Create((a, b) => b.Length != a.Length ? b.Length.CompareTo(a.Length) : string.Compare(a, b, StringComparison.OrdinalIgnoreCase)));
            while (pending.Count > 0)
            {
                var folder = pending.Min!;
                pending.Remove(folder);
                if (!IsStrictlyUnder(folder, root))
                {
                    continue;
                }

                try
                {
                    var extended = PathResolver.ToExtendedPath(folder);
                    if (Directory.Exists(extended) && !Directory.EnumerateFileSystemEntries(extended).Any())
                    {
                        FileDeleter.DeleteDirectoryEntry(folder);
                        pending.Add(Path.GetDirectoryName(folder)!);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // An app may still be using it; keeping an empty folder is harmless.
                }
            }
        }

        private string? DuplicateObjection(CleanupCandidate item, string path)
        {
            if (_keptCopies.Contains(path))
            {
                return "Grubun tüm kopyaları seçilmiş; son kopya korunur.";
            }

            var group = _request.DuplicateGroups.FirstOrDefault(g => g.Id == item.DuplicateGroupId);
            if (group is null)
            {
                return "Kopya grubu bilinmiyor; yeniden taranmalı.";
            }

            var survivor = group.Files.Any(f =>
                !AreEqual(f.Path, path)
                && (!_plannedDuplicates.Contains(f.Path) || _keptCopies.Contains(f.Path))
                && new FileInfo(PathResolver.ToExtendedPath(f.Path)) is { Exists: true } copy
                && copy.Length == group.Size
                && copy.LastWriteTimeUtc == f.LastWriteTimeUtc);
            return survivor ? null : "Grubun kalacak kopyası bulunamadı ya da değişti.";
        }

        /// <summary>
        /// The current lock on the item. A lock the user lifted counts as lifted only for the very
        /// path they saw: if the item now resolves somewhere else, every lock applies again.
        /// </summary>
        private string? LockReason(CleanupCandidate item, string path, bool isDirectory)
        {
            var lifted = AreEqual(path, item.Path) ? LiftedFor(item.Path) : [];
            return _exclusions.GetDeletionLock(path, isDirectory, lifted) is { } match ? LockText(match) : null;
        }

        private static string LockText(ExclusionMatch match) =>
            $"İstisna ile kilitli: {match.Rule.Label ?? match.Rule.Value}.";

        private static bool RoundTrips(string path) =>
            PathNormalizer.TryNormalize(path, out var normalized, out _) && AreEqual(normalized, path);

        private static CleanupItemResult Done(CleanupCandidate item, CleanupOutcome outcome, DeletionMethod method, long bytes, long files) =>
            new() { Candidate = item, Outcome = outcome, Method = method, Bytes = bytes, Files = files };

        private static CleanupItemResult Failed(CleanupCandidate item, DeletionMethod method, List<CleanupFailure> failures) =>
            new() { Candidate = item, Outcome = CleanupOutcome.Failed, Method = method, Failures = failures, Reason = failures.FirstOrDefault()?.Reason };

        private static CleanupItemResult FromRecycle(CleanupCandidate item, RecycleOutcome outcome, long bytes, long files) => outcome.Status switch
        {
            RecycleStatus.Recycled => Done(item, CleanupOutcome.Recycled, DeletionMethod.RecycleBin, bytes, files),
            RecycleStatus.DeletedPermanently => Done(item, CleanupOutcome.Deleted, DeletionMethod.Permanent, bytes, files) with
            {
                Reason = outcome.Error ?? "Windows öğeyi Geri Dönüşüm Kutusu yerine kalıcı olarak sildi.",
            },
            RecycleStatus.Cancelled => new CleanupItemResult
            {
                Candidate = item,
                Outcome = CleanupOutcome.Skipped,
                Method = DeletionMethod.RecycleBin,
                Reason = "Durduruldu; öğe yerinde duruyor.",
                Interrupted = true,
            },
            _ => new CleanupItemResult
            {
                Candidate = item,
                Outcome = CleanupOutcome.Failed,
                Method = DeletionMethod.RecycleBin,
                Reason = outcome.Error,
                Failures = [new CleanupFailure(outcome.Path, outcome.Error ?? "Taşınamadı.")],
            },
        };

        private static CleanupItemResult Summarise(
            CleanupCandidate item,
            DeletionMethod method,
            long files,
            long bytes,
            List<CleanupFailure> failures,
            string? skippedReason,
            bool interrupted = false)
        {
            var anythingDone = files > 0 || bytes > 0;
            if (interrupted)
            {
                var verb = method == DeletionMethod.RecycleBin ? "taşındı" : "silindi";
                return new CleanupItemResult
                {
                    Candidate = item,
                    Outcome = anythingDone ? CleanupOutcome.PartiallyCleaned : CleanupOutcome.Skipped,
                    Method = method,
                    Bytes = bytes,
                    Files = files,
                    Failures = failures,
                    Reason = anythingDone ? string.Create(Turkish, $"Durduruldu: {files:N0} dosya {verb}, kalanlar yerinde.") : "Durduruldu; öğe yerinde duruyor.",
                    Interrupted = true,
                };
            }

            var outcome = failures.Count == 0
                ? (method == DeletionMethod.RecycleBin ? CleanupOutcome.Recycled : CleanupOutcome.Deleted)
                : anythingDone ? CleanupOutcome.PartiallyCleaned : CleanupOutcome.Failed;

            return new CleanupItemResult
            {
                Candidate = item,
                Outcome = outcome,
                Method = method,
                Bytes = bytes,
                Files = files,
                Failures = failures,
                Reason = failures.Count > 0 ? $"{failures.Count} öğe silinemedi: {failures[0].Reason}" : skippedReason,
            };
        }
    }
}
