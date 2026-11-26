using System.Collections.Concurrent;
using System.Security.AccessControl;
using System.Security.Principal;
using NsfCleaner.Core.Drives;
using NsfCleaner.Core.Exclusions;
using NsfCleaner.Core.Paths;
using NsfCleaner.Core.Scanning;
using NsfCleaner.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace NsfCleaner.Tests.Scanning;

/// <summary>Read-only scans of isolated temp directories only.</summary>
public class ScanEngineTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    public async Task Counts_files_folders_and_sizes_and_builds_folder_totals(int workers)
    {
        using var temp = new TempDirectory();
        CreateFile(temp, @"a\x.bin", 100);
        CreateFile(temp, @"a\b\y.bin", 200);
        Directory.CreateDirectory(temp.Combine(@"a\b\c"));
        CreateFile(temp, "z.txt", 50);
        var observer = new CollectingObserver();

        var result = await ScanAsync(Request(temp.Path, workers), observer);

        Assert.False(result.WasCancelled);
        Assert.Empty(result.Errors);
        Assert.Equal(3, result.FileCount);
        Assert.Equal(4, result.FolderCount); // root, a, a\b, a\b\c
        Assert.Equal(350, result.TotalBytes);

        var root = Assert.Single(result.Roots);
        Assert.Equal(temp.Path, root.Path, ignoreCase: true);
        var tree = root.Tree!;
        Assert.Equal(350, tree.TotalSize);
        Assert.Equal(50, tree.OwnSize);
        Assert.Equal(1, tree.OwnFileCount);
        Assert.Equal(3, tree.TotalFolderCount);
        Assert.Equal(300, tree.Find(temp.Combine("a"))!.TotalSize);
        Assert.Equal(200, tree.Find(temp.Combine(@"a\b"))!.TotalSize);
        Assert.Equal(0, tree.Find(temp.Combine(@"a\b\c"))!.TotalFileCount);
        Assert.Equal(temp.Combine(@"a\b\c"), tree.Find(temp.Combine(@"a\b\c"))!.GetFullPath(), ignoreCase: true);

        Assert.Equal(3, observer.Files.Count);
        var y = Assert.Single(observer.Files, f => f.Name == "y.bin");
        Assert.Equal(200, y.Length);
        Assert.Equal(temp.Combine(@"a\b\y.bin"), y.FullPath, ignoreCase: true);
        Assert.Equal("b", y.Folder.Name);
        Assert.Equal(".bin", y.Extension);
        Assert.True(y.LastWriteTimeUtc > DateTime.UtcNow.AddMinutes(-10));
    }

    [Fact]
    public async Task Hidden_and_system_files_are_counted()
    {
        using var temp = new TempDirectory();
        var path = CreateFile(temp, "hidden.dat", 10);
        File.SetAttributes(path, FileAttributes.Hidden | FileAttributes.System);

        var result = await ScanAsync(Request(temp.Path));

        Assert.Equal(1, result.FileCount);
        Assert.Equal(10, result.TotalBytes);
    }

    [Fact]
    public async Task Junctions_are_listed_but_never_followed()
    {
        using var temp = new TempDirectory();
        using var outside = new TempDirectory();
        CreateFile(outside, "elsewhere.bin", 1000);
        CreateFile(temp, @"real\f.bin", 10);
        Junction.Create(temp.Combine("loop"), temp.Path);              // points back at the root
        Junction.Create(temp.Combine(@"real\out"), outside.Path);      // points outside the scan

        var result = await ScanAsync(Request(temp.Path, workers: 4));

        Assert.Empty(result.Errors);
        Assert.Equal(1, result.FileCount);
        Assert.Equal(10, result.TotalBytes);
        var tree = result.Roots[0].Tree!;
        foreach (var name in new[] { "loop", @"real\out" })
        {
            var link = tree.Find(temp.Combine(name))!;
            Assert.True(link.HasFlag(FolderFlags.Link));
            Assert.Empty(link.Children);
            Assert.Equal(0, link.TotalSize);
        }
    }

    [Fact]
    public async Task Folders_that_cannot_be_listed_are_recorded_and_skipped()
    {
        using var temp = new TempDirectory();
        CreateFile(temp, @"locked\secret.bin", 500);
        CreateFile(temp, @"open\visible.bin", 20);
        var locked = new DirectoryInfo(temp.Combine("locked"));
        var deny = new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!,
            FileSystemRights.ListDirectory,
            AccessControlType.Deny);

        var security = locked.GetAccessControl();
        security.AddAccessRule(deny);
        locked.SetAccessControl(security);
        try
        {
            var result = await ScanAsync(Request(temp.Path));

            Assert.Equal(1, result.FileCount);
            Assert.Equal(20, result.TotalBytes);
            var error = Assert.Single(result.Errors);
            Assert.Equal(ScanErrorKind.AccessDenied, error.Kind);
            Assert.Equal(locked.FullName, error.Path, ignoreCase: true);
            Assert.True(result.Roots[0].Tree!.Find(locked.FullName)!.HasFlag(FolderFlags.Inaccessible));
        }
        finally
        {
            security = locked.GetAccessControl();
            security.RemoveAccessRule(deny);
            locked.SetAccessControl(security);
        }
    }

    [Fact]
    public async Task Paths_beyond_MAX_PATH_are_scanned()
    {
        using var temp = new TempDirectory();
        var deep = temp.Path;
        while (deep.Length < 400)
        {
            deep = Path.Combine(deep, new string('d', 50));
        }

        Directory.CreateDirectory(deep);
        File.WriteAllBytes(Path.Combine(deep, "deep.bin"), new byte[30]);
        var observer = new CollectingObserver();

        var result = await ScanAsync(Request(temp.Path), observer);

        Assert.Empty(result.Errors);
        Assert.Equal(30, result.TotalBytes);
        Assert.True(Assert.Single(observer.Files).FullPath.Length > 400);
    }

    [Fact]
    public async Task Names_ending_in_a_dot_or_space_are_listed_as_they_are()
    {
        using var temp = new TempDirectory();
        var folder = temp.Combine("trailing.");
        var file = Path.Combine(folder, "name ");
        Directory.CreateDirectory(@"\\?\" + folder);
        File.WriteAllBytes(@"\\?\" + file, new byte[7]);
        var observer = new CollectingObserver();
        try
        {
            var result = await ScanAsync(Request(temp.Path), observer);

            Assert.Empty(result.Errors);
            Assert.Equal(7, result.TotalBytes);
            Assert.Equal(file, Assert.Single(observer.Files).FullPath, ignoreCase: true);
        }
        finally
        {
            File.Delete(@"\\?\" + file);
            Directory.Delete(@"\\?\" + folder);
        }
    }

    [Fact]
    public async Task Files_locked_by_another_process_are_still_counted()
    {
        using var temp = new TempDirectory();
        var path = CreateFile(temp, "in-use.log", 64);
        using var handle = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var result = await ScanAsync(Request(temp.Path));

        Assert.Empty(result.Errors);
        Assert.Equal(64, result.TotalBytes);
    }

    [Fact]
    public async Task Skip_scanning_exclusions_leave_folders_and_files_out_and_deletion_locks_do_not()
    {
        using var temp = new TempDirectory();
        CreateFile(temp, @"skipped\a.bin", 100);
        CreateFile(temp, @"locked\b.bin", 10);
        CreateFile(temp, @"art\poster.psd", 1000);
        CreateFile(temp, @"art\poster.png", 1);
        var observer = new CollectingObserver();
        var request = Request(temp.Path) with
        {
            Exclusions =
            [
                Rule(ExclusionKind.Folder, temp.Combine("skipped"), ExclusionMode.SkipScan),
                Rule(ExclusionKind.Folder, temp.Combine("locked"), ExclusionMode.LockDeletion),
                Rule(ExclusionKind.Extension, ".psd", ExclusionMode.SkipScan),
            ],
        };

        var result = await ScanAsync(request, observer);

        Assert.Equal(11, result.TotalBytes);
        Assert.Equal(["b.bin", "poster.png"], observer.Files.Select(f => f.Name).Order());
        var skipped = result.Roots[0].Tree!.Find(temp.Combine("skipped"))!;
        Assert.True(skipped.HasFlag(FolderFlags.Excluded));
        Assert.Empty(skipped.Children);
    }

    [Fact]
    public async Task Skip_scanning_rules_with_carve_outs_still_reach_the_carve_outs()
    {
        using var temp = new TempDirectory();
        CreateFile(temp, @"data\top.txt", 1);
        CreateFile(temp, @"data\p1\settings.json", 2);
        CreateFile(temp, @"data\p1\Cache\a.bin", 300);
        CreateFile(temp, @"data\p1\Cache\deeper\b.bin", 400);
        CreateFile(temp, @"data\p1\Other\c.bin", 5000);
        var request = Request(temp.Path) with
        {
            Exclusions = [Rule(ExclusionKind.Folder, temp.Combine("data"), ExclusionMode.SkipScan) with { AllowedSubpaths = [@"*\Cache"] }],
        };

        var result = await ScanAsync(request);

        Assert.Equal(700, result.TotalBytes);
        Assert.Equal(2, result.FileCount);
        Assert.True(result.Roots[0].Tree!.Find(temp.Combine(@"data\p1\Other"))!.HasFlag(FolderFlags.Excluded));
    }

    [Fact]
    public async Task Git_repositories_are_recognised_from_the_listing()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(temp.Combine(@"repo\.git"));
        CreateFile(temp, @"repo\src\Program.cs", 10);
        CreateFile(temp, @"repo\bin\app.dll", 20);
        CreateFile(temp, @"plain\file.txt", 1);
        var observer = new CollectingObserver();

        var result = await ScanAsync(Request(temp.Path), observer);

        var tree = result.Roots[0].Tree!;
        var repo = tree.Find(temp.Combine("repo"))!;
        Assert.True(repo.HasFlag(FolderFlags.GitRepository | FolderFlags.InGitRepository));
        var source = Assert.Single(observer.Files, f => f.Name == "Program.cs");
        Assert.Same(repo, source.Folder.GetGitRepositoryRoot());
        Assert.True(tree.Find(temp.Combine(@"repo\.git"))!.HasFlag(FolderFlags.InGitRepository));
        Assert.Null(tree.Find(temp.Combine("plain"))!.GetGitRepositoryRoot());
        Assert.False(tree.HasFlag(FolderFlags.InGitRepository));
    }

    [Fact]
    public async Task Git_rule_set_to_skip_scanning_leaves_whole_repositories_out()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(temp.Combine(@"repo\.git"));
        CreateFile(temp, @"repo\src\Program.cs", 10);
        CreateFile(temp, @"repo\node_modules\lib.js", 20);
        CreateFile(temp, @"plain\file.txt", 1);
        var request = Request(temp.Path) with
        {
            Exclusions = [Rule(ExclusionKind.GitRepositories, "", ExclusionMode.SkipScan)],
        };

        var result = await ScanAsync(request);

        Assert.Equal(1, result.TotalBytes);
        var repo = result.Roots[0].Tree!.Find(temp.Combine("repo"))!;
        Assert.True(repo.HasFlag(FolderFlags.Excluded | FolderFlags.GitRepository));
        Assert.Empty(repo.Children);
    }

    [Fact]
    public async Task A_git_folder_in_the_user_profile_does_not_make_it_a_repository()
    {
        using var temp = new TempDirectory();
        var profile = temp.Combine("profile");
        Directory.CreateDirectory(Path.Combine(profile, ".git"));
        CreateFile(temp, @"profile\AppData\Local\cache.bin", 5);
        var paths = new SystemPaths { UserProfile = profile };

        var result = await ScanAsync(Request(temp.Path), paths: paths);

        var node = result.Roots[0].Tree!.Find(profile)!;
        Assert.False(node.HasFlag(FolderFlags.GitRepository));
        Assert.Null(node.Find(Path.Combine(profile, @"AppData\Local"))!.GetGitRepositoryRoot());
    }

    [Fact]
    public async Task A_root_inside_a_repository_knows_its_enclosing_repository()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(temp.Combine(@"repo\.git"));
        CreateFile(temp, @"repo\src\Program.cs", 10);

        var result = await ScanAsync(Request(temp.Combine(@"repo\src")));

        var root = Assert.Single(result.Roots);
        Assert.Equal(temp.Combine("repo"), root.EnclosingGitRepository, ignoreCase: true);
        Assert.True(root.Tree!.HasFlag(FolderFlags.InGitRepository));
        Assert.Equal(10, result.TotalBytes);
    }

    [Fact]
    public async Task Nested_and_duplicate_roots_are_scanned_once()
    {
        using var temp = new TempDirectory();
        CreateFile(temp, @"a\x.bin", 100);
        CreateFile(temp, "y.bin", 1);

        var result = await ScanAsync(new ScanRequest { Roots = [temp.Combine("a"), temp.Path, temp.Path.ToUpperInvariant(), temp.Path + @"\"] });

        var root = Assert.Single(result.Roots);
        Assert.Equal(temp.Path, root.Path, ignoreCase: true);
        Assert.Equal(101, result.TotalBytes);
    }

    [Fact]
    public async Task Invalid_missing_and_network_roots_are_reported_and_valid_roots_still_scanned()
    {
        using var temp = new TempDirectory();
        CreateFile(temp, @"ok\x.bin", 3);
        var file = CreateFile(temp, "file.txt", 1);
        var missing = temp.Combine("missing");

        var result = await ScanAsync(new ScanRequest
        {
            Roots = [temp.Combine("ok"), missing, @"\\server\share\folder", @"relative\path", file],
        });

        Assert.Equal(3, result.TotalBytes);
        Assert.Equal(4, result.ErrorCount);
        Assert.Equal(ScanErrorKind.NotFound, Error(missing).Kind);
        Assert.Equal(ScanErrorKind.Unsupported, Error(@"\\server\share\folder").Kind);
        Assert.Equal(ScanErrorKind.Unsupported, Error(@"relative\path").Kind);
        Assert.Equal(ScanErrorKind.Unsupported, Error(file).Kind);

        ScanError Error(string requested) =>
            Assert.Single(result.Roots, r => r.RequestedPath == requested).Error!;
    }

    [Fact]
    public async Task A_root_reached_through_a_junction_is_scanned_at_its_real_location()
    {
        using var temp = new TempDirectory();
        CreateFile(temp, @"real\x.bin", 9);
        Junction.Create(temp.Combine("link"), temp.Combine("real"));
        var observer = new CollectingObserver();

        var result = await ScanAsync(Request(temp.Combine("link")), observer);

        Assert.Equal(temp.Combine("real"), result.Roots[0].Path, ignoreCase: true);
        Assert.Equal(temp.Combine(@"real\x.bin"), Assert.Single(observer.Files).FullPath, ignoreCase: true);
    }

    [Fact]
    public async Task A_root_inside_a_skipped_folder_is_not_scanned()
    {
        using var temp = new TempDirectory();
        CreateFile(temp, @"skip\inner\x.bin", 9);
        var request = Request(temp.Combine(@"skip\inner")) with
        {
            Exclusions = [Rule(ExclusionKind.Folder, temp.Combine("skip"), ExclusionMode.SkipScan)],
        };

        var result = await ScanAsync(request);

        Assert.True(result.Roots[0].Tree!.HasFlag(FolderFlags.Excluded));
        Assert.Equal(0, result.FileCount);
    }

    [Fact]
    public async Task Pause_waits_for_workers_to_park_and_resume_finishes_the_scan()
    {
        using var temp = new TempDirectory();
        for (var i = 0; i < 30; i++)
        {
            CreateFile(temp, $@"f{i:00}\file.bin", 1);
        }

        using var observer = new BlockingObserver();
        using var session = CreateEngine().Start(Request(temp.Path, workers: 1), observer, Ct);

        Assert.True(observer.Entered.Wait(Timeout, Ct));
        session.Pause();
        Assert.Equal(ScanState.Pausing, session.State); // the worker is still busy with a file

        observer.Release.Set();
        await WaitUntil(() => session.State == ScanState.Paused);
        var paused = session.GetProgress();
        await Task.Delay(300, Ct);
        var later = session.GetProgress();
        Assert.Equal(paused.FilesScanned, later.FilesScanned);
        Assert.Equal(paused.Elapsed, later.Elapsed);
        Assert.False(session.Completion.IsCompleted);

        session.Resume();
        var result = await session.Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(ScanState.Completed, session.State);
        Assert.Equal(30, result.FileCount);
        Assert.Equal(1.0, session.GetProgress().Fraction);
    }

    [Fact]
    public async Task Cancel_returns_what_was_read_and_marks_the_rest_not_scanned()
    {
        using var temp = new TempDirectory();
        for (var i = 0; i < 30; i++)
        {
            CreateFile(temp, $@"f{i:00}\file.bin", 1);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var observer = new CancellingObserver(cts, afterFiles: 5);
        using var session = CreateEngine().Start(Request(temp.Path, workers: 1), observer, cts.Token);

        var result = await session.Completion.WaitAsync(Timeout, Ct);

        Assert.True(result.WasCancelled);
        Assert.Equal(ScanState.Cancelled, session.State);
        Assert.Equal(5, result.FileCount);
        Assert.Equal(25, result.Roots[0].Tree!.Children.Count(c => c.HasFlag(FolderFlags.NotScanned)));
    }

    [Fact]
    public async Task An_observer_failure_faults_the_scan()
    {
        using var temp = new TempDirectory();
        CreateFile(temp, @"a\x.bin", 1);
        CreateFile(temp, @"b\y.bin", 1);
        using var session = CreateEngine().Start(Request(temp.Path), new ThrowingObserver(), Ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.Completion.WaitAsync(Timeout, Ct));

        Assert.Equal("boom", error.Message);
        Assert.Equal(ScanState.Faulted, session.State);
    }

    [Fact]
    public async Task Progress_matches_the_result_once_completed()
    {
        using var temp = new TempDirectory();
        CreateFile(temp, @"a\x.bin", 100);
        CreateFile(temp, "y.bin", 1);
        using var session = CreateEngine().Start(Request(temp.Path), cancellationToken: Ct);

        var result = await session.Completion.WaitAsync(Timeout, Ct);
        var progress = session.GetProgress();

        Assert.Equal(ScanState.Completed, progress.State);
        Assert.Equal(result.FileCount, progress.FilesScanned);
        Assert.Equal(result.FolderCount, progress.FoldersScanned);
        Assert.Equal(result.TotalBytes, progress.BytesScanned);
        Assert.Null(progress.EstimatedTotalBytes); // a folder, not a whole volume
        Assert.Equal(1.0, progress.Fraction);
    }

    [Fact]
    public async Task Many_workers_produce_the_same_tree_as_one()
    {
        using var temp = new TempDirectory();
        var expectedFiles = 0;
        var expectedBytes = 0L;
        for (var a = 0; a < 12; a++)
        {
            for (var b = 0; b < 12; b++)
            {
                for (var c = 0; c < 3; c++)
                {
                    var size = (a * 31) + (b * 7) + c + 1;
                    CreateFile(temp, $@"a{a}\b{b}\c{c}.bin", size);
                    expectedFiles++;
                    expectedBytes += size;
                }
            }
        }

        var one = await ScanAsync(Request(temp.Path, workers: 1));
        var many = await ScanAsync(Request(temp.Path, workers: 12));

        foreach (var result in new[] { one, many })
        {
            Assert.Equal(expectedFiles, result.FileCount);
            Assert.Equal(expectedBytes, result.TotalBytes);
            Assert.Equal(1 + 12 + 144, result.FolderCount);
        }

        var oneSizes = one.Roots[0].Tree!.EnumerateSubtree().ToDictionary(n => n.GetFullPath(), n => n.TotalSize);
        var manySizes = many.Roots[0].Tree!.EnumerateSubtree().ToDictionary(n => n.GetFullPath(), n => n.TotalSize);
        Assert.Equal(oneSizes.OrderBy(p => p.Key), manySizes.OrderBy(p => p.Key));
    }

    /// <summary>
    /// Opt-in speed measurement on a real folder or volume (read-only). Set
    /// NSFCLEANER_BENCH_ROOT (optionally NSFCLEANER_BENCH_WORKERS, and NSFCLEANER_BENCH_OUTPUT
    /// to append the summary to a file), then run:
    /// dotnet test --project tests/NsfCleaner.Tests --filter-method "*Benchmark*" --explicit only
    /// </summary>
    [Fact(Explicit = true)]
    public async Task Benchmark_scan_of_NSFCLEANER_BENCH_ROOT()
    {
        var root = Environment.GetEnvironmentVariable("NSFCLEANER_BENCH_ROOT");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(root), "NSFCLEANER_BENCH_ROOT is not set.");
        int? workers = int.TryParse(Environment.GetEnvironmentVariable("NSFCLEANER_BENCH_WORKERS"), out var w) ? w : null;

        var heapBefore = GC.GetTotalMemory(forceFullCollection: true);
        using var session = CreateEngine().Start(new ScanRequest { Roots = [root!], MaxDegreeOfParallelismPerVolume = workers }, cancellationToken: Ct);
        var result = await session.Completion.WaitAsync(TimeSpan.FromHours(1), Ct);
        var treeBytes = GC.GetTotalMemory(forceFullCollection: true) - heapBefore;
        GC.KeepAlive(result);

        var drive = result.Roots[0].Drive;
        var errorKinds = string.Join(", ", result.Errors.GroupBy(e => e.Kind).Select(g => $"{g.Key} {g.Count():N0}"));
        var summary =
            $"{DateTime.Now:yyyy-MM-dd HH:mm} {root} | workers {workers?.ToString() ?? "auto"} | " +
            $"{result.FileCount:N0} files, {result.FolderCount:N0} folders, {result.TotalBytes / 1e9:N2} GB " +
            $"(volume used {drive?.UsedBytes / 1e9:N2} GB) | {result.Duration.TotalSeconds:N1} s, " +
            $"{result.FileCount / Math.Max(0.001, result.Duration.TotalSeconds):N0} files/s | " +
            $"tree {treeBytes / 1e6:N0} MB, peak working set {System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64 / 1e6:N0} MB | " +
            $"{result.ErrorCount:N0} errors ({errorKinds}) | {drive?.MediaKind}, {drive?.BusKind}, {drive?.Model}";

        TestContext.Current.TestOutputHelper?.WriteLine(summary);
        if (Environment.GetEnvironmentVariable("NSFCLEANER_BENCH_OUTPUT") is { Length: > 0 } output)
        {
            File.AppendAllText(output, summary + Environment.NewLine);
        }
    }

    private static ScanEngine CreateEngine(SystemPaths? paths = null) =>
        new(new DriveDetector(), paths ?? new SystemPaths(), NullLogger<ScanEngine>.Instance);

    private static async Task<ScanResult> ScanAsync(ScanRequest request, IScanObserver? observer = null, SystemPaths? paths = null)
    {
        using var session = CreateEngine(paths).Start(request, observer, Ct);
        return await session.Completion.WaitAsync(Timeout, Ct);
    }

    private static ScanRequest Request(string root, int workers = 4) =>
        new() { Roots = [root], MaxDegreeOfParallelismPerVolume = workers };

    private static ExclusionRule Rule(ExclusionKind kind, string value, ExclusionMode mode) =>
        new() { Id = Guid.NewGuid().ToString("N"), Kind = kind, Value = value, Mode = mode };

    private static string CreateFile(TempDirectory temp, string relativePath, int size)
    {
        var path = temp.Combine(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Condition not reached in time.");
            await Task.Delay(10, Ct);
        }
    }

    private sealed class CollectingObserver : IScanObserver
    {
        public ConcurrentBag<ScannedFile> Files { get; } = new();

        public void OnFile(in ScannedFile file) => Files.Add(file);
    }

    private sealed class BlockingObserver : IScanObserver, IDisposable
    {
        private int _calls;

        public ManualResetEventSlim Entered { get; } = new();

        public ManualResetEventSlim Release { get; } = new();

        public void OnFile(in ScannedFile file)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                Entered.Set();
                Release.Wait(Timeout);
            }
        }

        public void Dispose()
        {
            Release.Set();
            Entered.Dispose();
            Release.Dispose();
        }
    }

    private sealed class CancellingObserver(CancellationTokenSource cts, int afterFiles) : IScanObserver
    {
        private int _calls;

        public void OnFile(in ScannedFile file)
        {
            if (Interlocked.Increment(ref _calls) == afterFiles)
            {
                cts.Cancel();
            }
        }
    }

    private sealed class ThrowingObserver : IScanObserver
    {
        public void OnFile(in ScannedFile file) => throw new InvalidOperationException("boom");
    }
}
