using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Config;
using NsfCleaner.Core.Deletion;
using NsfCleaner.Core.Drives;
using NsfCleaner.Core.Exclusions;
using NsfCleaner.Core.Models;
using NsfCleaner.Core.Protection;
using NsfCleaner.Core.Scanning;
using NsfCleaner.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace NsfCleaner.Tests.Deletion;

/// <summary>
/// Deletion tests. Everything happens inside an isolated mock system under %TEMP%; the
/// Recycle Bin is a fake that moves items into another temp folder, so the user's real
/// Recycle Bin is neither filled nor emptied.
/// </summary>
public class CleanupExecutorTests : IDisposable
{
    private static readonly DateTime Now = DateTime.UtcNow;

    private readonly MockSystem _mock = new();
    private readonly FakeShellRecycleBin _bin = new();
    private readonly TempDirectory _outside = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _mock.Dispose();
        _bin.Dispose();
        _outside.Dispose();
    }

    [Fact]
    public async Task Dry_run_checks_and_counts_everything_but_deletes_nothing()
    {
        var old = Old(_mock.CreateFile(@"Users\me\AppData\Local\Temp\old.tmp", "12345"), 3);
        var big = _mock.CreateFile(@"Data\big.bin", "1234567890");

        var result = await ExecuteAsync(Request([Contents(@"Users\me\AppData\Local\Temp", new ContentFilter { MinAge = TimeSpan.FromDays(1) }), FileItem(big)]) with { DryRun = true });

        Assert.True(result.DryRun);
        Assert.All(result.Items, i => Assert.Equal(CleanupOutcome.WouldClean, i.Outcome));
        Assert.Equal(15, result.Bytes);
        Assert.True(File.Exists(old));
        Assert.True(File.Exists(big));
        Assert.Empty(_bin.Calls);

        var log = AuditLog.Read(result.AuditLogPath!);
        Assert.True(log[0].DryRun);
        Assert.Equal(2, log.Count(r => r.Type == "item"));
    }

    [Fact]
    public async Task Recycle_mode_moves_items_to_the_Recycle_Bin_and_permanent_mode_deletes_them()
    {
        var recycled = _mock.CreateFile(@"Data\a.bin", "aaa");
        var deleted = _mock.CreateFile(@"Data\b.bin", "bbbb");

        var first = await ExecuteAsync(Request([FileItem(recycled)]));
        var second = await ExecuteAsync(Request([FileItem(deleted)]) with { Mode = DeleteMode.Permanent });

        Assert.Equal((CleanupOutcome.Recycled, DeletionMethod.RecycleBin, 3L), (first.Items[0].Outcome, first.Items[0].Method, first.Items[0].Bytes));
        Assert.Equal((CleanupOutcome.Deleted, DeletionMethod.Permanent, 4L), (second.Items[0].Outcome, second.Items[0].Method, second.Items[0].Bytes));
        Assert.False(File.Exists(recycled));
        Assert.False(File.Exists(deleted));
        Assert.Equal(1, _bin.ItemCount); // only the recycled one is recoverable
    }

    [Fact]
    public async Task Caches_can_go_permanently_while_review_items_stay_recyclable()
    {
        _mock.CreateFile(@"Users\me\AppData\Local\npm-cache\_cacache\index", "cache");
        var review = _mock.CreateFile(@"Data\big.bin", "big");

        var result = await ExecuteAsync(Request([Contents(@"Users\me\AppData\Local\npm-cache", level: RiskLevel.Regenerable), FileItem(review)]) with { DeleteCachesPermanently = true });

        Assert.Equal(DeletionMethod.Permanent, result.Items.Single(i => i.Candidate.Kind == CandidateKind.FolderContents).Method);
        Assert.Equal(DeletionMethod.RecycleBin, result.Items.Single(i => i.Candidate.Kind == CandidateKind.File).Method);
        Assert.Equal(["recycle:" + review], _bin.Calls);
        Assert.True(Directory.Exists(_mock.At(@"Users\me\AppData\Local\npm-cache")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_mock.At(@"Users\me\AppData\Local\npm-cache")));
    }

    [Fact]
    public async Task Protection_and_current_exclusions_are_checked_again_whatever_the_candidate_says()
    {
        var system = _mock.CreateFile(@"Windows\System32\driver.sys", "sys");
        var personal = _mock.CreateFile(@"Users\me\Documents\thesis.docx", "doc");
        var userLocked = _mock.CreateFile(@"Data\keep\notes.txt", "notes");
        var settings = AppSettings.Default with
        {
            Exclusions = new ExclusionSettings
            {
                UserRules = [new Core.Exclusions.ExclusionRule { Id = "u", Kind = Core.Exclusions.ExclusionKind.Folder, Value = _mock.At(@"Data\keep") }],
            },
        };

        var result = await ExecuteAsync(
            Request([FileItem(system, RiskLevel.Safe), FileItem(personal, RiskLevel.Safe), FileItem(userLocked, RiskLevel.Safe)]) with { Mode = DeleteMode.Permanent },
            settings);

        Assert.All(result.Items, i => Assert.Equal(CleanupOutcome.Skipped, i.Outcome));
        Assert.StartsWith("Korunuyor", result.Items[0].Reason);
        Assert.StartsWith("İstisna", result.Items[1].Reason);
        Assert.StartsWith("İstisna", result.Items[2].Reason);
        Assert.True(File.Exists(system) && File.Exists(personal) && File.Exists(userLocked));
    }

    [Fact]
    public async Task A_reviewed_file_that_changed_since_the_analysis_is_left_alone()
    {
        var file = Old(_mock.CreateFile(@"Data\report.bin", "v1"), 10);
        var candidate = FileItem(file);
        File.WriteAllText(file, "v2 - edited after the scan");

        var result = await ExecuteAsync(Request([candidate]) with { Mode = DeleteMode.Permanent });

        Assert.Equal(CleanupOutcome.Skipped, result.Items[0].Outcome);
        Assert.Contains("değişti", result.Items[0].Reason);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task Deleting_a_folder_removes_links_inside_it_but_never_their_targets()
    {
        _outside.CreateFile(@"precious\photo.jpg", "photo");
        _mock.CreateFile(@"Data\project\node_modules\lib\index.js", "js");
        Junction.Create(_mock.At(@"Data\project\node_modules\linked"), _outside.Combine("precious"));

        var result = await ExecuteAsync(Request([FolderItem(@"Data\project\node_modules")]) with { Mode = DeleteMode.Permanent });

        Assert.Equal(CleanupOutcome.Deleted, result.Items[0].Outcome);
        Assert.Equal(1, result.Items[0].Files);
        Assert.False(Directory.Exists(_mock.At(@"Data\project\node_modules")));
        Assert.True(File.Exists(_outside.Combine(@"precious\photo.jpg")));
    }

    [Fact]
    public async Task A_folder_whose_link_leads_into_a_protected_place_is_refused_as_a_whole()
    {
        _mock.CreateFile(@"Data\cache\a.tmp", "a");
        Junction.Create(_mock.At(@"Data\cache\sys"), _mock.At(@"Windows\System32"));

        var result = await ExecuteAsync(Request([FolderItem(@"Data\cache")]) with { Mode = DeleteMode.Permanent });

        Assert.Equal(CleanupOutcome.Skipped, result.Items[0].Outcome);
        Assert.Contains(ProtectionReasonText.Describe(ProtectionReason.ContainsProtectedItem), result.Items[0].Reason);
        Assert.True(File.Exists(_mock.At(@"Data\cache\a.tmp")));
    }

    [Fact]
    public async Task A_folder_with_a_Git_repository_inside_is_never_deleted()
    {
        _mock.CreateFile(@"Data\dist\vendored\.git\HEAD", "ref");
        _mock.CreateFile(@"Data\dist\bundle.js", "js");

        var result = await ExecuteAsync(Request([FolderItem(@"Data\dist")]) with { Mode = DeleteMode.Permanent });

        Assert.Equal(CleanupOutcome.Skipped, result.Items[0].Outcome);
        Assert.Contains("Git", result.Items[0].Reason);
        Assert.True(File.Exists(_mock.At(@"Data\dist\bundle.js")));
    }

    [Fact]
    public async Task Folder_contents_with_an_age_filter_remove_only_old_files_and_the_folders_they_emptied()
    {
        const string temp = @"Users\me\AppData\Local\Temp";
        Old(_mock.CreateFile($@"{temp}\old.tmp", "1234"), 3);
        Old(_mock.CreateFile($@"{temp}\sub\old2.tmp", "12"), 3);
        _mock.CreateFile($@"{temp}\keep\new.tmp", "fresh");
        Old(_mock.CreateFile($@"{temp}\keep\old3.tmp", "1"), 3);
        Old(_mock.CreateFile($@"{temp}\autosave.blend", "blend"), 3);
        _outside.CreateFile("linked.tmp", "outside");
        Old(_outside.Combine("linked.tmp"), 3);
        Junction.Create(_mock.At($@"{temp}\link"), _outside.Path);

        var result = await ExecuteAsync(Request([Contents(temp, new ContentFilter { MinAge = TimeSpan.FromDays(1) })]) with { Mode = DeleteMode.Permanent });

        var item = result.Items[0];
        Assert.Equal(CleanupOutcome.Deleted, item.Outcome);
        Assert.Equal((3L, 7L), (item.Files, item.Bytes));
        Assert.Contains("atlandı", item.Reason); // the .blend autosave and the link
        Assert.False(Directory.Exists(_mock.At($@"{temp}\sub")));
        Assert.True(File.Exists(_mock.At($@"{temp}\keep\new.tmp")));
        Assert.True(File.Exists(_mock.At($@"{temp}\autosave.blend")));
        Assert.True(Directory.Exists(_mock.At(temp)));
        Assert.True(File.Exists(_outside.Combine("linked.tmp")));
    }

    [Fact]
    public async Task Folder_contents_without_a_filter_are_recycled_as_whole_top_level_items()
    {
        const string cache = @"Users\me\AppData\Local\Google\Chrome\User Data\Default\Cache";
        _mock.CreateFile($@"{cache}\Cache_Data\data_0", "0000");
        _mock.CreateFile($@"{cache}\Cache_Data\f_000001", "11");
        _mock.CreateFile($@"{cache}\index", "i");
        _mock.CreateFile(@"Users\me\AppData\Local\Google\Chrome\User Data\Default\Preferences", "{}");

        var result = await ExecuteAsync(Request([Contents(cache, level: RiskLevel.Regenerable)]));

        Assert.Equal((CleanupOutcome.Recycled, 3L, 7L), (result.Items[0].Outcome, result.Items[0].Files, result.Items[0].Bytes));
        Assert.Equal(2, _bin.Calls.Count); // Cache_Data as one folder + index
        Assert.Empty(Directory.EnumerateFileSystemEntries(_mock.At(cache)));
        Assert.True(File.Exists(_mock.At(@"Users\me\AppData\Local\Google\Chrome\User Data\Default\Preferences")));
    }

    [Fact]
    public async Task Selecting_every_copy_of_a_duplicate_group_still_keeps_one()
    {
        var a = Old(_mock.CreateFile(@"Data\a.bin", "same"), 30);
        var b = Old(_mock.CreateFile(@"Data\b.bin", "same"), 20);
        var c = Old(_mock.CreateFile(@"Data\c.bin", "same"), 10);
        var group = Group(a, b, c);

        var result = await ExecuteAsync(new CleanupRequest
        {
            Items = [Duplicate(a, group), Duplicate(b, group), Duplicate(c, group)],
            DuplicateGroups = [group],
            Mode = DeleteMode.Permanent,
        });

        Assert.Equal(CleanupOutcome.Skipped, result.Items.Single(i => i.Candidate.Path == a).Outcome);
        Assert.All(result.Items.Where(i => i.Candidate.Path != a), i => Assert.Equal(CleanupOutcome.Deleted, i.Outcome));
        Assert.True(File.Exists(a));
    }

    [Fact]
    public async Task A_duplicate_is_kept_when_the_copy_that_should_remain_is_gone()
    {
        var a = Old(_mock.CreateFile(@"Data\a.bin", "same"), 30);
        var b = Old(_mock.CreateFile(@"Data\b.bin", "same"), 20);
        var group = Group(a, b);
        File.Delete(a);

        var result = await ExecuteAsync(new CleanupRequest { Items = [Duplicate(b, group)], DuplicateGroups = [group], Mode = DeleteMode.Permanent });

        Assert.Equal(CleanupOutcome.Skipped, result.Items[0].Outcome);
        Assert.True(File.Exists(b));
    }

    [Fact]
    public async Task A_shortcut_that_works_again_is_not_deleted()
    {
        var target = _mock.At(@"Data\app.exe");
        var shortcut = ShortcutFile.Create(_mock.At(@"Users\me\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\App.lnk"), target);
        _mock.CreateFile(@"Data\app.exe", "reinstalled");

        var result = await ExecuteAsync(Request([FileItem(shortcut, RiskLevel.Safe, CleanupCategory.BrokenShortcuts)]) with { Mode = DeleteMode.Permanent });

        Assert.Equal(CleanupOutcome.Skipped, result.Items[0].Outcome);
        Assert.True(File.Exists(shortcut));
    }

    [Fact]
    public async Task The_Recycle_Bin_is_emptied_first_item_by_item_so_what_this_run_recycles_stays()
    {
        _bin.Put(_mock.CreateFile(@"Old\x.bin", "12345"));
        _bin.Put(_mock.CreateFile(@"Old\y.bin", "678"));
        var file = _mock.CreateFile(@"Data\a.bin", "a");
        var root = Path.GetPathRoot(_mock.RootPath)!;
        var bin = BinItem(root);

        var dryRun = await ExecuteAsync(Request([FileItem(file), bin]) with { DryRun = true }, recycleBinInfo: new FakeRecycleBin((8, 2)));
        Assert.Empty(_bin.Calls);
        Assert.Equal(2, _bin.ItemCount);
        Assert.Equal(CleanupOutcome.WouldClean, dryRun.Items.Single(i => i.Candidate.Kind == CandidateKind.RecycleBin).Outcome);

        var result = await ExecuteAsync(Request([FileItem(file), bin]), recycleBinInfo: new FakeRecycleBin((8, 2)));

        Assert.Equal(["recycle:" + file], _bin.Calls); // never the shell's all-or-nothing empty
        Assert.Equal((CleanupOutcome.Deleted, DeletionMethod.EmptyRecycleBin, 8L, 2L), (result.Items[0].Outcome, result.Items[0].Method, result.Items[0].Bytes, result.Items[0].Files));
        Assert.Equal(1, _bin.ItemCount); // only what this run recycled
        Assert.Equal(1, _bin.ChangedNotifications);
    }

    [Fact]
    public async Task A_volume_without_a_bin_folder_is_emptied_by_the_shell()
    {
        var root = Path.GetPathRoot(_mock.RootPath)!;
        _bin.HasBinFolder = false;

        var result = await ExecuteAsync(Request([BinItem(root)]), recycleBinInfo: new FakeRecycleBin((500, 2)));

        Assert.Equal(["empty:" + root], _bin.Calls);
        Assert.Equal((CleanupOutcome.Deleted, 500L), (result.Items[0].Outcome, result.Items[0].Bytes));
    }

    [Fact]
    public async Task Emptying_the_Recycle_Bin_removes_whole_items_never_follows_links_and_leaves_unknown_files()
    {
        _mock.CreateFile(@"Old\folder\a.txt", "aaaa");
        _mock.CreateFile(@"Old\folder\sub\b.txt", "bb");
        _bin.Put(_mock.At(@"Old\folder"));
        var precious = _outside.CreateFile(@"precious\keep.txt", "keep");
        Junction.Create(Path.Combine(_bin.BinPath, "$RJUNCT"), Path.GetDirectoryName(precious)!);
        File.WriteAllBytes(Path.Combine(_bin.BinPath, "$IJUNCT"), [2, 0, 0, 0, 0, 0, 0, 0]);
        var desktopIni = Path.Combine(_bin.BinPath, "desktop.ini");
        File.WriteAllText(desktopIni, "[.ShellClassInfo]");
        var stray = Path.Combine(_bin.BinPath, "$RSTRAY.tmp"); // data without a record: may be a recycle in progress
        File.WriteAllText(stray, "x");
        var root = Path.GetPathRoot(_mock.RootPath)!;

        var result = await ExecuteAsync(Request([BinItem(root)]), recycleBinInfo: new FakeRecycleBin((6, 2)));

        Assert.Equal((CleanupOutcome.Deleted, 6L, 2L), (result.Items[0].Outcome, result.Items[0].Bytes, result.Items[0].Files));
        Assert.Equal(0, _bin.ItemCount);
        Assert.Equal(["$RSTRAY.tmp", "desktop.ini"], Directory.GetFileSystemEntries(_bin.BinPath).Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase));
        Assert.True(File.Exists(precious)); // the junction went, its target did not
    }

    [Fact]
    public async Task Files_in_use_are_reported_and_the_rest_is_still_cleaned()
    {
        const string temp = @"Users\me\AppData\Local\Temp";
        Old(_mock.CreateFile($@"{temp}\a.tmp", "aa"), 3);
        var busy = Old(_mock.CreateFile($@"{temp}\busy.tmp", "bbb"), 3);
        using (new FileStream(busy, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var result = await ExecuteAsync(Request([Contents(temp, new ContentFilter { MinAge = TimeSpan.FromDays(1) })]) with { Mode = DeleteMode.Permanent });

            var item = result.Items[0];
            Assert.Equal(CleanupOutcome.PartiallyCleaned, item.Outcome);
            Assert.Equal(2, item.Bytes);
            Assert.Equal(busy, Assert.Single(item.Failures).Path, ignoreCase: true);
            Assert.Contains("kullanılıyor", item.Failures[0].Reason);
        }
    }

    [Fact]
    public async Task Read_only_files_and_folders_are_deleted_permanently()
    {
        var file = _mock.CreateFile(@"Data\old\readonly.txt", "ro");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        File.SetAttributes(_mock.At(@"Data\old"), FileAttributes.Directory | FileAttributes.ReadOnly);

        var result = await ExecuteAsync(Request([FolderItem(@"Data\old")]) with { Mode = DeleteMode.Permanent });

        Assert.Equal(CleanupOutcome.Deleted, result.Items[0].Outcome);
        Assert.False(Directory.Exists(_mock.At(@"Data\old")));
    }

    [Fact]
    public async Task Cancelling_stops_between_items_and_the_log_says_so()
    {
        var first = _mock.CreateFile(@"Data\1.bin", "1");
        var second = _mock.CreateFile(@"Data\2.bin", "2");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var progress = new SynchronousProgress<CleanupProgress>(p =>
        {
            if (p.ItemsDone == 1)
            {
                cts.Cancel();
            }
        });

        var result = await Executor().ExecuteAsync(Request([FileItem(first), FileItem(second)]) with { Mode = DeleteMode.Permanent }, AppSettings.Default, progress, cts.Token);

        Assert.True(result.Cancelled);
        Assert.Single(result.Items);
        Assert.False(File.Exists(first));
        Assert.True(File.Exists(second));
        Assert.True(AuditLog.Read(result.AuditLogPath!).Last().Cancelled);
    }

    [Fact]
    public async Task The_audit_log_records_every_item_and_survives_an_interrupted_last_line()
    {
        var file = _mock.CreateFile(@"Data\a.bin", "abc");
        var missing = _mock.At(@"Data\gone.bin");

        var result = await ExecuteAsync(Request([FileItem(file), FileItem(missing)]) with { Mode = DeleteMode.Permanent });
        File.AppendAllText(result.AuditLogPath!, "{\"type\":\"item\",\"path\":\"C:\\\\half");

        var log = AuditLog.Read(result.AuditLogPath!);
        Assert.Equal(["session", "item", "item", "summary"], log.Select(r => r.Type));
        Assert.Equal(DeleteMode.Permanent, log[0].Mode);
        Assert.Equal((file, CleanupOutcome.Deleted, 3L), (log[1].Path, log[1].Outcome!.Value, log[1].Bytes!.Value));
        Assert.Equal(CleanupOutcome.Skipped, log[2].Outcome);
        Assert.Equal(3, log[3].TotalBytes);
        Assert.StartsWith(_mock.At(@"Users\me\AppData\Local\NSF Cleaner\history"), result.AuditLogPath!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(result.AuditLogPath, AuditLog.List(new AppPaths(_mock.Paths.AppDataDirectory!).HistoryDirectory)[0]);
    }

    [Fact]
    public async Task Without_an_audit_log_nothing_is_deleted()
    {
        var file = _mock.CreateFile(@"Data\a.bin", "abc");
        File.WriteAllText(_mock.At(@"Users\me\AppData\Local\NSF Cleaner\history"), "a file where the folder should be");

        var result = await ExecuteAsync(Request([FileItem(file)]) with { Mode = DeleteMode.Permanent });

        Assert.Null(result.AuditLogPath);
        Assert.Equal(CleanupOutcome.Skipped, result.Items[0].Outcome);
        Assert.Contains("Denetim kaydı", result.Items[0].Reason);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task Names_ending_in_a_dot_are_never_deleted_from_folder_contents()
    {
        const string temp = @"Users\me\AppData\Local\Temp";
        var odd = _mock.At($@"{temp}\odd.");
        File.WriteAllText(@"\\?\" + odd, "x");
        FileAge.Set(@"\\?\" + odd, 3, Now);
        Old(_mock.CreateFile($@"{temp}\normal.tmp", "y"), 3);
        try
        {
            var result = await ExecuteAsync(Request([Contents(temp, new ContentFilter { MinAge = TimeSpan.FromDays(1) })]) with { Mode = DeleteMode.Permanent });

            Assert.Equal(1, result.Items[0].Files);
            Assert.True(File.Exists(@"\\?\" + odd));
        }
        finally
        {
            File.Delete(@"\\?\" + odd);
        }
    }

    [Fact]
    public async Task A_shell_that_deleted_instead_of_recycling_is_reported_truthfully()
    {
        var file = _mock.CreateFile(@"Data\a.bin", "a");
        _bin.ForcedStatus = RecycleStatus.DeletedPermanently;

        var result = await ExecuteAsync(Request([FileItem(file)]));

        Assert.Equal((CleanupOutcome.Deleted, DeletionMethod.Permanent), (result.Items[0].Outcome, result.Items[0].Method));
        Assert.NotNull(result.Items[0].Reason);
    }

    [Fact]
    public void The_shell_sink_vetoes_every_delete_that_would_not_go_to_the_Recycle_Bin()
    {
        var sink = new ShellRecycleBin.RecycleSink();

        Assert.Equal(0, sink.PreDeleteItem(0x80, null!));               // TSF_DELETE_RECYCLE_IF_POSSIBLE
        Assert.Equal(ShellInterop.ErrorAborted, sink.PreDeleteItem(0, null!));
        Assert.Equal(ShellInterop.ErrorAborted, sink.PreDeleteItem(0x40, null!));
    }

    [Fact]
    public async Task Analysis_then_cleanup_of_the_preselected_items_end_to_end()
    {
        Old(_mock.CreateFile(@"Users\me\AppData\Local\Temp\old.tmp", "old"), 3);
        _mock.CreateFile(@"Users\me\AppData\Local\Google\Chrome\User Data\Default\Cache\Cache_Data\f_1", "cache");
        _mock.CreateFile(@"Users\me\AppData\Local\Google\Chrome\User Data\Default\Login Data", "secret");
        _mock.CreateFile(@"Users\me\AppData\LocalLow\NVIDIA\PerDriverVersion\DXCache\s.bin", "shader");
        _mock.CreateFile(@"Users\me\AppData\LocalLow\Studio\Game\save.dat", "save");
        _mock.CreateFile(@"Users\me\Documents\thesis.docx", "thesis");
        var settings = AppSettings.Default;
        var analyzer = new CleanupAnalyzer(_mock.Paths, new ProtectionGuard(_mock.Paths), new FakeSoftwareCatalog(), new FakeRecycleBin(), new FixedTimeProvider(Now), NullLogger<CleanupAnalyzer>.Instance);
        var analysis = analyzer.BeginAnalysis(settings);
        using var session = new ScanEngine(new DriveDetector(), _mock.Paths, NullLogger<ScanEngine>.Instance)
            .Start(new ScanRequest { Roots = [_mock.RootPath], Exclusions = analysis.Exclusions }, analysis, Ct);
        var report = await analysis.CompleteAsync(await session.Completion.WaitAsync(TimeSpan.FromSeconds(60), Ct), cancellationToken: Ct);

        var result = await ExecuteAsync(new CleanupRequest { Items = report.Candidates.Where(c => c.IsPreselected).ToList(), Mode = DeleteMode.Permanent }, settings);

        Assert.NotEmpty(result.Items);
        Assert.All(result.Items, i => Assert.Equal(CleanupOutcome.Deleted, i.Outcome));
        Assert.False(File.Exists(_mock.At(@"Users\me\AppData\Local\Temp\old.tmp")));
        Assert.False(File.Exists(_mock.At(@"Users\me\AppData\Local\Google\Chrome\User Data\Default\Cache\Cache_Data\f_1")));
        Assert.False(File.Exists(_mock.At(@"Users\me\AppData\LocalLow\NVIDIA\PerDriverVersion\DXCache\s.bin")));
        Assert.True(File.Exists(_mock.At(@"Users\me\AppData\Local\Google\Chrome\User Data\Default\Login Data")));
        Assert.True(File.Exists(_mock.At(@"Users\me\AppData\LocalLow\Studio\Game\save.dat")));
        Assert.True(File.Exists(_mock.At(@"Users\me\Documents\thesis.docx")));
        Assert.True(Directory.Exists(_mock.At(@"Users\me\AppData\Local\Temp")));
    }

    [Fact]
    public async Task A_lock_lifted_for_one_item_lets_only_that_item_go_and_is_audited()
    {
        var unlocked = _mock.CreateFile(@"Users\me\Documents\old-video.mp4", "video");
        var stillLocked = _mock.CreateFile(@"Users\me\Documents\other.mp4", "other");
        var lift = new LockOverride(unlocked, BuiltInExclusions.PersonalDocumentsId);

        var result = await ExecuteAsync(
            Request([FileItem(unlocked), FileItem(stillLocked)]) with { Mode = DeleteMode.Permanent, UnlockedItems = [lift] });

        Assert.Equal(CleanupOutcome.Deleted, result.Items.Single(i => i.Candidate.Path == unlocked).Outcome);
        Assert.Equal(CleanupOutcome.Skipped, result.Items.Single(i => i.Candidate.Path == stillLocked).Outcome);
        Assert.False(File.Exists(unlocked));
        Assert.True(File.Exists(stillLocked));

        var record = AuditLog.Read(result.AuditLogPath!).Single(r => r.Type == "item" && r.Path == unlocked);
        Assert.Equal([BuiltInExclusions.PersonalDocumentsId], record.LiftedLocks!);
    }

    [Fact]
    public async Task Lifting_one_lock_leaves_every_other_lock_in_force()
    {
        var psd = _mock.CreateFile(@"Users\me\Documents\design.psd", "layers");
        var inner = _mock.CreateFile(@"Data\project\keep\notes.txt", "notes");
        var elsewhere = _mock.CreateFile(@"Users\me\Documents\elsewhere.mp4", "video");
        var settings = AppSettings.Default with
        {
            Exclusions = new ExclusionSettings
            {
                UserRules = [new ExclusionRule { Id = "u-keep", Kind = ExclusionKind.Folder, Value = _mock.At(@"Data\project\keep") }],
            },
        };

        var result = await ExecuteAsync(
            Request([FileItem(psd), FolderItem(@"Data\project"), FileItem(elsewhere)]) with
            {
                Mode = DeleteMode.Permanent,
                UnlockedItems =
                [
                    new LockOverride(psd, BuiltInExclusions.PersonalDocumentsId),      // the .psd rule still applies
                    new LockOverride(_mock.At(@"Data\project"), "u-keep"),            // an excluded item inside still locks the folder
                    new LockOverride(_mock.At(@"Users\me\Documents\other.mp4"), BuiltInExclusions.PersonalDocumentsId), // another path
                ],
            },
            settings);

        Assert.All(result.Items, i => Assert.Equal(CleanupOutcome.Skipped, i.Outcome));
        Assert.True(File.Exists(psd));
        Assert.True(File.Exists(inner));
        Assert.True(File.Exists(elsewhere));
    }

    [Fact]
    public async Task A_lifted_lock_never_touches_protected_items()
    {
        var system = _mock.CreateFile(@"Windows\System32\kernel.dll", "kernel");

        var result = await ExecuteAsync(
            Request([FileItem(system)]) with { Mode = DeleteMode.Permanent, UnlockedItems = [new LockOverride(system, "anything")] });

        Assert.Equal(CleanupOutcome.Skipped, result.Items[0].Outcome);
        Assert.True(File.Exists(system));
    }

    [Fact]
    public async Task A_folder_scan_inside_the_temp_folder_cleans_only_what_was_scanned()
    {
        var scanned = Old(_mock.CreateFile(@"Users\me\AppData\Local\Temp\sub\old.tmp", "old"), 3);
        var outside = Old(_mock.CreateFile(@"Users\me\AppData\Local\Temp\other.tmp", "old"), 3);
        var settings = AppSettings.Default;
        var analyzer = new CleanupAnalyzer(_mock.Paths, new ProtectionGuard(_mock.Paths), new FakeSoftwareCatalog(), new FakeRecycleBin(), new FixedTimeProvider(Now), NullLogger<CleanupAnalyzer>.Instance);
        var analysis = analyzer.BeginAnalysis(settings, offerRecycleBins: false);
        using var session = new ScanEngine(new DriveDetector(), _mock.Paths, NullLogger<ScanEngine>.Instance)
            .Start(new ScanRequest { Roots = [_mock.At(@"Users\me\AppData\Local\Temp\sub")], Exclusions = analysis.Exclusions }, analysis, Ct);
        var report = await analysis.CompleteAsync(await session.Completion.WaitAsync(TimeSpan.FromSeconds(60), Ct), cancellationToken: Ct);

        var result = await ExecuteAsync(new CleanupRequest { Items = report.Candidates.Where(c => c.IsPreselected).ToList(), Mode = DeleteMode.Permanent }, settings);

        Assert.Equal(CleanupOutcome.Deleted, Assert.Single(result.Items).Outcome);
        Assert.False(File.Exists(scanned));
        Assert.True(File.Exists(outside));
        Assert.True(Directory.Exists(_mock.At(@"Users\me\AppData\Local\Temp\sub")));
    }

    private CleanupExecutor Executor(IRecycleBinInfo? recycleBinInfo = null) => new(
        _mock.Paths,
        new AppPaths(_mock.Paths.AppDataDirectory!),
        new ProtectionGuard(_mock.Paths),
        _bin,
        recycleBinInfo ?? new FakeRecycleBin(),
        _bin,
        new FixedTimeProvider(Now),
        NullLogger<CleanupExecutor>.Instance);

    private Task<CleanupResult> ExecuteAsync(CleanupRequest request, AppSettings? settings = null, IRecycleBinInfo? recycleBinInfo = null) =>
        Executor(recycleBinInfo).ExecuteAsync(request, settings ?? AppSettings.Default, cancellationToken: Ct);

    private static CleanupRequest Request(IReadOnlyList<CleanupCandidate> items) => new() { Items = items };

    private static CleanupCandidate BinItem(string root) => new()
    {
        Path = root,
        Kind = CandidateKind.RecycleBin,
        Category = CleanupCategory.RecycleBin,
        Level = RiskLevel.Safe,
        RuleId = "recycle-bin",
        Title = "Geri Dönüşüm Kutusu",
    };

    private static CleanupCandidate FileItem(string path, RiskLevel level = RiskLevel.Review, CleanupCategory category = CleanupCategory.LargeFiles) => new()
    {
        Path = path,
        Kind = CandidateKind.File,
        Category = category,
        Level = level,
        RuleId = "test",
        Title = "test",
        LastWriteTimeUtc = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null,
    };

    private CleanupCandidate FolderItem(string relative) => new()
    {
        Path = _mock.At(relative),
        Kind = CandidateKind.Folder,
        Category = CleanupCategory.DevBuildOutput,
        Level = RiskLevel.Regenerable,
        RuleId = "test",
        Title = "test",
    };

    private CleanupCandidate Contents(string relative, ContentFilter? filter = null, RiskLevel level = RiskLevel.Safe) => new()
    {
        Path = _mock.At(relative),
        Kind = CandidateKind.FolderContents,
        Category = CleanupCategory.TempFiles,
        Level = level,
        RuleId = "test",
        Title = "test",
        Filter = filter,
    };

    private static DuplicateGroup Group(params string[] paths) => new()
    {
        Id = "group1",
        Hash = "00",
        Size = new FileInfo(paths[0]).Length,
        Files = paths.Select((p, i) => new DuplicateFile(p, File.GetCreationTimeUtc(p), File.GetLastWriteTimeUtc(p), IsSuggestedKeeper: i == 0)).ToList(),
    };

    private static CleanupCandidate Duplicate(string path, DuplicateGroup group) =>
        FileItem(path, RiskLevel.Review, CleanupCategory.Duplicates) with { DuplicateGroupId = group.Id, Size = group.Size };

    private static string Old(string path, double days) => FileAge.Set(path, days, Now);
}
