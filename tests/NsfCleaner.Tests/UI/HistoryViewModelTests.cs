using NsfCleaner.Core.Cleanup;
using NsfCleaner.Tests.TestSupport;
using NsfCleaner.UI.Services;
using NsfCleaner.UI.ViewModels;
using NsfCleaner.UI.ViewModels.Dialogs;

namespace NsfCleaner.Tests.UI;

/// <summary>The history page over real audit logs written by cleanups of a mock system.</summary>
public class HistoryViewModelTests : IDisposable
{
    private readonly UiHarness _ui = new();

    private HistoryViewModel Page => _ui.Get<HistoryViewModel>();

    public void Dispose() => _ui.Dispose();

    [Fact]
    public void Without_logs_the_page_explains_where_they_will_be()
    {
        Page.OnNavigatedTo();

        Assert.False(Page.HasSessions);
        Assert.False(Page.HasSelection);
    }

    [Fact]
    public async Task Cleanups_and_simulations_are_listed_newest_first_with_their_items()
    {
        FileAge.Set(_ui.Mock.CreateFile(@"Users\me\AppData\Local\Temp\old.tmp", "old temp"), 3);
        _ui.Mock.CreateFile(@"Users\me\AppData\Local\Google\Chrome\User Data\Default\Cache\Cache_Data\f_1", "cache");
        await _ui.ScanAsync();
        _ui.Dialogs.Answer = d => d is CleanupReportDialogViewModel { IsPreview: true } ? DialogChoice.Secondary : FakeDialogService.Accept(d);
        await _ui.Results.PreviewCommand.ExecuteAsync(null);
        await _ui.Results.CleanCommand.ExecuteAsync(null);

        Page.OnNavigatedTo();

        Assert.Equal(["Geri Dönüşüm Kutusu", "Simülasyon"], Page.Sessions.Select(s => s.ModeText));
        var cleanup = Page.Sessions[0];
        Assert.Same(cleanup, Page.SelectedSession);
        Assert.Equal("Tamamlandı", cleanup.StatusText);
        Assert.Equal(2, cleanup.Cleaned);
        Assert.Equal(2, Page.VisibleDetails.Count);
        Assert.All(Page.VisibleDetails, r => Assert.Equal("Geri Dönüşüm Kutusuna taşındı", r.OutcomeText));
        Assert.Contains(Page.VisibleDetails, r => r.Name == "Tarayıcı önbellekleri");
        Assert.Equal("Kutuya taşınan", Page.DetailTiles[1].Label);

        Page.SelectedSession = Page.Sessions[1];
        Assert.True(Page.SelectedSession.IsDryRun);
        Assert.Equal("temizlenecekti", Page.SelectedSession.BytesCaption);
        Assert.All(Page.VisibleDetails, r => Assert.Equal("Geri Dönüşüm Kutusuna taşınacak", r.OutcomeText));

        Page.ShowDryRuns = false;
        Assert.Equal(["Geri Dönüşüm Kutusu"], Page.Sessions.Select(s => s.ModeText));
        Assert.Same(Page.Sessions[0], Page.SelectedSession);
    }

    [Fact]
    public void An_interrupted_run_is_shown_as_unfinished_and_counted_from_its_items()
    {
        var folder = _ui.AppPaths.HistoryDirectory;
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "cleanup-20261126-101500-abcdef12.jsonl"),
            """
            {"type":"session","time":"2026-11-26T07:15:00+00:00","dryRun":false,"mode":"permanent","itemCount":3}
            {"type":"item","time":"2026-11-26T07:15:01+00:00","path":"C:\\x\\a.tmp","kind":"file","outcome":"deleted","method":"permanent","bytes":100}
            {"type":"item","time":"2026-11-26T07:15:02+00:00","path":"C:\\x\\b.tmp","kind":"file","outcome":"skipped","reason":"Artık yok."}
            {"type":"item","time":"2026-11-26T07:15:0
            """);

        Page.OnNavigatedTo();

        var session = Assert.Single(Page.Sessions);
        Assert.Equal("Yarım kaldı", session.StatusText);
        Assert.Equal("Kalıcı silme", session.ModeText);
        Assert.Equal((1, 1, 0), (session.Cleaned, session.Skipped, session.Failed));
        Assert.Equal("100 B", session.BytesText);
        Assert.Contains(Page.VisibleDetails, r => r.Reason == "Artık yok.");

        Page.DetailFilter = ReportFilter.Problems;
        Assert.Equal(["b.tmp"], Page.VisibleDetails.Select(r => r.Name));
    }

    [Fact]
    public void Folder_and_file_shortcuts_open_in_Explorer()
    {
        var folder = _ui.AppPaths.HistoryDirectory;
        Directory.CreateDirectory(folder);
        var log = Path.Combine(folder, "cleanup-20261126-101500-abcdef12.jsonl");
        File.WriteAllText(log, """{"type":"session","time":"2026-11-26T07:15:00+00:00","dryRun":true}""" + "\n");
        Page.OnNavigatedTo();

        Page.OpenHistoryFolderCommand.Execute(null);
        Page.ShowLogFileCommand.Execute(null);

        Assert.Equal([folder], _ui.Shell.OpenedFolders);
        Assert.Equal([log], _ui.Shell.Shown);
    }
}
