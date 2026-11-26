using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Config;
using NsfCleaner.Core.Deletion;
using NsfCleaner.Core.Models;
using NsfCleaner.Core.Protection;
using NsfCleaner.Tests.TestSupport;
using NsfCleaner.UI.Helpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace NsfCleaner.Tests.Deletion;

/// <summary>
/// "Durdur" inside a large item and the progress reported meanwhile: a Recycle Bin emptied item
/// by item, a folder deleted permanently, folder contents moved to the Recycle Bin. Everything
/// happens in a mock system under %TEMP%; the Recycle Bin is the fake one.
/// </summary>
public class StopAndProgressTests : IDisposable
{
    private static readonly DateTime Now = DateTime.UtcNow;

    private readonly MockSystem _mock = new();
    private readonly FakeShellRecycleBin _bin = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Root => Path.GetPathRoot(_mock.RootPath)!;

    public void Dispose()
    {
        _mock.Dispose();
        _bin.Dispose();
    }

    [Fact]
    public async Task Emptying_the_Recycle_Bin_reports_files_and_bytes_against_its_size()
    {
        for (var i = 0; i < 5; i++)
        {
            _bin.Put(_mock.CreateFile($@"Old\{i}.bin", new string('x', 100)));
        }

        var reports = new List<CleanupProgress>();
        var progress = new SynchronousProgress<CleanupProgress>(reports.Add);

        var result = await Executor(new FakeRecycleBin((500, 5))).ExecuteAsync(Request([BinItem()]), AppSettings.Default, progress, Ct);

        Assert.Equal(CleanupOutcome.Deleted, result.Items[0].Outcome);
        var start = reports[0];
        Assert.Equal((CandidateKind.RecycleBin, DeletionMethod.EmptyRecycleBin), (start.Item!.Kind, start.Method));
        Assert.Equal($"{CleanupProgressText.DriveName(Root)} Geri Dönüşüm Kutusu boşaltılıyor", CleanupProgressText.Activity(start));
        Assert.Null(CleanupProgressText.Location(start)); // not "C:\", which reads like the whole drive

        var inside = reports.Where(r => r.ItemFiles > 0).ToList();
        Assert.NotEmpty(inside); // the first file is reported at once, then at most ten times a second
        Assert.All(inside, r => Assert.Equal(500L, r.ItemTotalBytes));
        Assert.Equal(100L, inside[0].ItemBytes);
        Assert.InRange(inside[0].Fraction, 0.19, 0.21);
        Assert.Contains("Bu öğede 1 dosya silindi", CleanupProgressText.ItemDetail(inside[0]));
        Assert.Null(reports[^1].CurrentItem);
        Assert.Equal(500L, reports[^1].Bytes);
    }

    [Fact]
    public async Task Stopping_while_the_Recycle_Bin_is_emptied_ends_at_the_next_file_and_keeps_whole_entries()
    {
        for (var i = 0; i < 40; i++)
        {
            _bin.Put(_mock.CreateFile($@"Old\{i:00}.bin", "0123456789"));
        }

        var later = _mock.CreateFile(@"Data\later.bin", "later");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var progress = new SynchronousProgress<CleanupProgress>(p =>
        {
            if (p.ItemFiles > 0)
            {
                stop.Cancel(); // "Durdur" as soon as the first file is gone
            }
        });

        var result = await Executor(new FakeRecycleBin((400, 40))).ExecuteAsync(
            Request([BinItem(), FileItem(later)]) with { Mode = DeleteMode.Permanent }, AppSettings.Default, progress, stop.Token);

        Assert.True(result.Cancelled);
        var bin = Assert.Single(result.Items); // nothing after the bin was started
        Assert.True(bin.Interrupted);
        Assert.Equal((CleanupOutcome.PartiallyCleaned, 1L, 10L), (bin.Outcome, bin.Files, bin.Bytes));
        Assert.Contains("39 öğe kutuda duruyor", bin.Reason);
        Assert.Equal(39, _bin.ItemCount);

        // Every record left still has its data: nothing invisible, nothing half-listed.
        foreach (var record in Directory.GetFiles(_bin.BinPath, "$I*"))
        {
            Assert.True(File.Exists(Path.Combine(_bin.BinPath, "$R" + Path.GetFileName(record)[2..])));
        }

        Assert.True(File.Exists(later));
        Assert.True(AuditLog.Read(result.AuditLogPath!).Last().Cancelled);
    }

    [Fact]
    public async Task Stopping_inside_a_recycled_folder_keeps_its_record_so_it_stays_visible()
    {
        for (var i = 0; i < 30; i++)
        {
            _mock.CreateFile($@"Old\big\{i:00}.bin", "0123456789");
        }

        _bin.Put(_mock.At(@"Old\big"));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var progress = new SynchronousProgress<CleanupProgress>(p =>
        {
            if (p.ItemFiles > 0)
            {
                stop.Cancel();
            }
        });

        var result = await Executor(new FakeRecycleBin((300, 1))).ExecuteAsync(Request([BinItem()]), AppSettings.Default, progress, stop.Token);

        var item = Assert.Single(result.Items);
        Assert.True(item.Interrupted);
        Assert.Equal(1L, item.Files);
        Assert.Equal(1, _bin.ItemCount); // the partly emptied folder is still listed in the bin
        Assert.Equal(29, Directory.GetFiles(Directory.GetDirectories(_bin.BinPath, "$R*").Single()).Length);
    }

    [Fact]
    public async Task Stopping_inside_a_large_folder_being_deleted_permanently_ends_at_the_next_file()
    {
        for (var i = 0; i < 200; i++)
        {
            _mock.CreateFile($@"Data\build\obj\{i:000}.o", "object");
        }

        var later = _mock.CreateFile(@"Data\later.bin", "later");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var reports = new List<CleanupProgress>();
        var progress = new SynchronousProgress<CleanupProgress>(p =>
        {
            reports.Add(p);
            if (p.ItemFiles > 0)
            {
                stop.Cancel(); // the first file is reported at once; "Durdur" right after it
            }
        });

        var result = await Executor().ExecuteAsync(
            Request([FolderItem(@"Data\build"), FileItem(later)]) with { Mode = DeleteMode.Permanent }, AppSettings.Default, progress, stop.Token);

        var folder = Assert.Single(result.Items);
        Assert.True(result.Cancelled);
        Assert.True(folder.Interrupted);
        Assert.Equal(CleanupOutcome.PartiallyCleaned, folder.Outcome);
        Assert.InRange(folder.Files, 1, 10);
        Assert.StartsWith("Durduruldu:", folder.Reason);
        Assert.Equal(200 - folder.Files, Directory.GetFiles(_mock.At(@"Data\build\obj")).Length);
        Assert.True(File.Exists(later));
        Assert.Contains(reports, r => r.Method == DeletionMethod.Permanent && r.ItemTotalBytes == 1200);
        Assert.StartsWith("Kalıcı olarak siliniyor: build", CleanupProgressText.Activity(reports[0]));
    }

    [Fact]
    public async Task Stopping_while_folder_contents_go_to_the_Recycle_Bin_leaves_the_rest_in_place()
    {
        const string cache = @"Users\me\AppData\Local\npm-cache";
        for (var i = 0; i < 6; i++)
        {
            _mock.CreateFile($@"{cache}\{i}.dat", "data");
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var moved = 0;
        _bin.BeforeEach = _ =>
        {
            if (++moved == 3)
            {
                stop.Cancel(); // pressed while Windows works through the batch
            }
        };

        var result = await Executor().ExecuteAsync(Request([Contents(cache)]), AppSettings.Default, null, stop.Token);

        var item = Assert.Single(result.Items);
        Assert.True(result.Cancelled);
        Assert.True(item.Interrupted);
        Assert.Equal((CleanupOutcome.PartiallyCleaned, 2L), (item.Outcome, item.Files));
        Assert.Contains("taşındı", item.Reason);
        Assert.Empty(item.Failures); // stopped is not failed
        Assert.Equal(4, Directory.GetFiles(_mock.At(cache)).Length);
    }

    [Fact]
    public void The_report_calls_a_stopped_item_stopped_not_failed()
    {
        var bin = BinItem();
        var result = new CleanupResult
        {
            Cancelled = true,
            Items =
            [
                new CleanupItemResult
                {
                    Candidate = bin,
                    Outcome = CleanupOutcome.PartiallyCleaned,
                    Method = DeletionMethod.EmptyRecycleBin,
                    Bytes = 1024,
                    Files = 3,
                    Reason = "Durduruldu: 3 öğe silindi, 37 öğe kutuda duruyor.",
                    Interrupted = true,
                },
            ],
        };

        var report = NsfCleaner.UI.ViewModels.Dialogs.CleanupReportDialogViewModel.ForResult(result, null);

        Assert.Equal("Temizlik durduruldu", report.Title);
        var row = Assert.Single(report.Rows);
        Assert.Equal("Durduruldu · kısmen temizlendi", row.OutcomeText);
        Assert.Equal("0", report.Tiles.Single(t => t.Label == "Silinemeyen").Value);
        Assert.Equal("1 KB", report.Tiles.Single(t => t.Label == "Boşalan alan").Value);
    }

    [Fact]
    public void The_shell_sink_ends_the_operation_once_stop_is_requested()
    {
        using var stop = new CancellationTokenSource();
        var sink = new ShellRecycleBin.RecycleSink(stop.Token);

        Assert.Equal(0, sink.StartOperations());
        Assert.Equal(0, sink.PreDeleteItem(0x80, null!));
        Assert.Equal(0, sink.UpdateProgress(10, 1));
        Assert.False(sink.Aborted);

        stop.Cancel();

        Assert.Equal(ShellInterop.ErrorAborted, sink.UpdateProgress(10, 2)); // even in the middle of one large folder
        Assert.Equal(ShellInterop.ErrorAborted, sink.PreDeleteItem(0x80, null!));
        Assert.True(sink.Aborted);
    }

    [Fact]
    public void Shell_error_codes_are_explained_in_Turkish()
    {
        Assert.Equal("Erişim reddedildi (yönetici izni gerekebilir).", FileDeleter.DescribeShellResult(unchecked((int)0x80270021)));
        Assert.Equal("Dosya başka bir program tarafından kullanılıyor.", FileDeleter.DescribeShellResult(unchecked((int)0x80270027)));
        Assert.StartsWith("Windows hata kodu 0x8027", FileDeleter.DescribeShellResult(unchecked((int)0x802700FF)));
    }

    [Fact]
    public void Progress_texts_name_the_drive_and_what_happens_to_the_item()
    {
        var file = new CleanupCandidate { Path = @"D:\Videos\movie.mkv", Kind = CandidateKind.File, Category = CleanupCategory.LargeFiles, Level = RiskLevel.Review, RuleId = "x", Title = "Büyük dosya" };
        var bin = BinItem() with { Path = @"D:\" };

        Assert.Equal("D: Geri Dönüşüm Kutusu boşaltılıyor", CleanupProgressText.Activity(new CleanupProgress(0, 2, 0, @"D:\") { Item = bin, Method = DeletionMethod.EmptyRecycleBin }));
        Assert.Equal("Geri Dönüşüm Kutusuna taşınıyor: movie.mkv", CleanupProgressText.Activity(new CleanupProgress(1, 2, 0, file.Path) { Item = file, Method = DeletionMethod.RecycleBin }));
        Assert.Equal("Denetleniyor: movie.mkv", CleanupProgressText.Activity(new CleanupProgress(1, 2, 0, file.Path) { Item = file, Method = DeletionMethod.None }));
        Assert.Equal("Tamamlanıyor…", CleanupProgressText.Activity(new CleanupProgress(2, 2, 10, null)));
        Assert.Equal("1 / 2 öğe · 3 KB", CleanupProgressText.Overall(new CleanupProgress(1, 2, 1024, file.Path) { ItemBytes = 2048 }));
        Assert.Equal("10 GB silinecek", CleanupProgressText.ItemDetail(new CleanupProgress(0, 1, 0, @"D:\") { Item = bin, Method = DeletionMethod.EmptyRecycleBin, ItemTotalBytes = 10L << 30 }));
    }

    private CleanupExecutor Executor(IRecycleBinInfo? info = null) => new(
        _mock.Paths,
        new AppPaths(_mock.Paths.AppDataDirectory!),
        new ProtectionGuard(_mock.Paths),
        _bin,
        info ?? new FakeRecycleBin(),
        _bin,
        new FixedTimeProvider(Now),
        NullLogger<CleanupExecutor>.Instance);

    private static CleanupRequest Request(IReadOnlyList<CleanupCandidate> items) => new() { Items = items };

    private CleanupCandidate BinItem() => new()
    {
        Path = Root,
        Kind = CandidateKind.RecycleBin,
        Category = CleanupCategory.RecycleBin,
        Level = RiskLevel.Safe,
        RuleId = "recycle-bin",
        Title = "Geri Dönüşüm Kutusu",
    };

    private static CleanupCandidate FileItem(string path) => new()
    {
        Path = path,
        Kind = CandidateKind.File,
        Category = CleanupCategory.LargeFiles,
        Level = RiskLevel.Review,
        RuleId = "test",
        Title = "test",
        LastWriteTimeUtc = File.GetLastWriteTimeUtc(path),
    };

    private CleanupCandidate FolderItem(string relative) => new()
    {
        Path = _mock.At(relative),
        Kind = CandidateKind.Folder,
        Category = CleanupCategory.DevBuildOutput,
        Level = RiskLevel.Regenerable,
        RuleId = "test",
        Title = "test",
        Size = 1200,
    };

    private CleanupCandidate Contents(string relative) => new()
    {
        Path = _mock.At(relative),
        Kind = CandidateKind.FolderContents,
        Category = CleanupCategory.PackageCache,
        Level = RiskLevel.Regenerable,
        RuleId = "test",
        Title = "test",
    };
}
