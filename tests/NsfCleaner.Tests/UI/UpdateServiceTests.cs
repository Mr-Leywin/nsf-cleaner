using NsfCleaner.Core.Updates;
using NsfCleaner.Tests.TestSupport;
using NsfCleaner.UI.Services;
using NsfCleaner.UI.ViewModels.Dialogs;

namespace NsfCleaner.Tests.UI;

/// <summary>
/// The update flow in the app, against a fake GitHub and a fake installer: nothing goes to the
/// network, no exe is replaced and no process is started.
/// </summary>
public class UpdateServiceTests : IDisposable
{
    private readonly UiHarness _ui = new();

    private static ReleaseInfo Newer => FakeUpdateClient.Release("9.0.0");

    [Fact]
    public async Task Start_tidies_up_and_announces_a_newer_release()
    {
        _ui.UpdateClient.Result = new(UpdateCheckStatus.Available, Newer);

        await _ui.Updates.StartAsync(TimeSpan.Zero);

        Assert.Equal(1, _ui.Updater.CleanUps);
        Assert.Equal(1, _ui.UpdateClient.Checks);
        Assert.Equal(UpdateState.Available, _ui.Updates.State);
        Assert.True(_ui.Main.Updates.ShowInSidebar);
        Assert.Equal("NSF Cleaner 9.0.0 hazır.", _ui.Main.Updates.AvailableText);
        Assert.Contains("Yeni sürüm var: NSF Cleaner 9.0.0", _ui.Updates.StatusText);
        Assert.Contains($"Kullandığın sürüm {AppVersion.Text}", _ui.Updates.StatusText);
    }

    [Fact]
    public async Task With_automatic_checks_off_start_does_not_ask_github()
    {
        _ui.Updates.CheckAutomatically = false;

        await _ui.Updates.StartAsync(TimeSpan.Zero);

        Assert.False(_ui.Settings.Current.Updates.CheckAutomatically);
        Assert.Equal(0, _ui.UpdateClient.Checks);
        Assert.Equal(1, _ui.Updater.CleanUps);
        Assert.Equal(UpdateState.Idle, _ui.Updates.State);
        Assert.Contains("Otomatik denetim kapalı", _ui.Updates.StatusText);
    }

    [Fact]
    public async Task A_skipped_release_is_not_announced_on_start_but_a_manual_check_shows_it()
    {
        _ui.UpdateClient.Result = new(UpdateCheckStatus.Available, Newer);
        await _ui.Updates.CheckAsync(manual: false);
        _ui.Updates.SkipCommand.Execute(null);

        Assert.Equal("9.0.0", _ui.Settings.Current.Updates.SkippedVersion);
        Assert.False(_ui.Updates.ShowInSidebar);

        await _ui.Updates.CheckAsync(manual: false);
        Assert.True(_ui.Updates.IsAvailable);
        Assert.False(_ui.Updates.ShowInSidebar);

        await _ui.Updates.CheckNowCommand.ExecuteAsync(null);
        Assert.True(_ui.Updates.ShowInSidebar);

        // A release newer than the skipped one is announced again.
        _ui.UpdateClient.Result = new(UpdateCheckStatus.Available, FakeUpdateClient.Release("9.1.0"));
        await _ui.Updates.CheckAsync(manual: false);
        Assert.True(_ui.Updates.ShowInSidebar);
    }

    [Fact]
    public async Task Up_to_date_and_failed_checks_say_so()
    {
        _ui.UpdateClient.Result = new(UpdateCheckStatus.UpToDate);
        await _ui.Updates.CheckNowCommand.ExecuteAsync(null);
        Assert.Equal(UpdateState.UpToDate, _ui.Updates.State);
        Assert.StartsWith($"Güncelsin: NSF Cleaner {AppVersion.Text} son sürüm.", _ui.Updates.StatusText);
        Assert.False(_ui.Updates.InstallCommand.CanExecute(null));

        _ui.UpdateClient.Result = new(UpdateCheckStatus.Failed, Problem: "GitHub'a bağlanılamadı (test).");
        await _ui.Updates.CheckNowCommand.ExecuteAsync(null);
        Assert.Equal(UpdateState.Failed, _ui.Updates.State);
        Assert.StartsWith("Güncellemeler denetlenemedi: GitHub'a bağlanılamadı (test).", _ui.Updates.StatusText);
        Assert.False(_ui.Updates.ShowInSidebar);
    }

    [Fact]
    public async Task Nothing_is_downloaded_until_the_user_agrees()
    {
        _ui.UpdateClient.Result = new(UpdateCheckStatus.Available, Newer);
        await _ui.Updates.CheckAsync(manual: false);

        await _ui.Updates.InstallCommand.ExecuteAsync(null); // the fake dialogs decline by default

        var asked = Assert.Single(_ui.Dialogs.OfType<MessageDialogViewModel>());
        Assert.Equal("NSF Cleaner 9.0.0 sürümüne güncelle", asked.Title);
        Assert.Contains(asked.Bullets, b => b.Contains("SHA-256", StringComparison.Ordinal));
        Assert.Empty(_ui.UpdateClient.Downloads);
        Assert.Empty(_ui.Updater.Installs);
    }

    [Fact]
    public async Task After_agreeing_the_verified_download_is_installed()
    {
        _ui.UpdateClient.Result = new(UpdateCheckStatus.Available, Newer);
        _ui.UpdateClient.Payload = [7, 7, 7];
        await _ui.Updates.CheckAsync(manual: false);
        _ui.Dialogs.Answer = FakeDialogService.Accept;

        await _ui.Updates.InstallCommand.ExecuteAsync(null);

        var download = Assert.Single(_ui.UpdateClient.Downloads);
        Assert.StartsWith(_ui.Updater.DownloadFolder, download, StringComparison.OrdinalIgnoreCase);
        var install = Assert.Single(_ui.Updater.Installs);
        Assert.Equal(download, install.File);
        Assert.Equal("9.0.0", install.Version);
        Assert.Equal([7, 7, 7], install.Content);
        var progress = Assert.Single(_ui.Dialogs.OfType<ProgressDialogViewModel>());
        Assert.False(progress.IsOpen);
    }

    [Fact]
    public async Task A_download_that_fails_verification_is_not_installed_and_the_user_is_told()
    {
        _ui.UpdateClient.Result = new(UpdateCheckStatus.Available, Newer);
        _ui.UpdateClient.DownloadError = new UpdateVerificationException("SHA-256 değeri sürümdekiyle eşleşmiyor; dosya bozuk ya da değiştirilmiş.");
        await _ui.Updates.CheckAsync(manual: false);
        _ui.Dialogs.Answer = FakeDialogService.Accept;

        await _ui.Updates.InstallCommand.ExecuteAsync(null);

        Assert.Empty(_ui.Updater.Installs);
        var told = _ui.Dialogs.OfType<MessageDialogViewModel>().Last();
        Assert.Equal("Güncelleme yapılamadı", told.Title);
        Assert.Contains("SHA-256", told.Message, StringComparison.Ordinal);
        Assert.Contains("Kullandığın sürüm değişmedi.", told.Bullets);
        Assert.Equal(UpdateState.Available, _ui.Updates.State);
    }

    [Fact]
    public async Task A_copy_that_cannot_replace_itself_offers_the_release_page_instead()
    {
        _ui.UpdateClient.Result = new(UpdateCheckStatus.Available, Newer);
        _ui.Updater.CannotInstall = "Bu kopya kaynak koddan çalışıyor; kendini güncelleyemez.";
        await _ui.Updates.CheckAsync(manual: false);
        _ui.Dialogs.Answer = FakeDialogService.Accept;

        await _ui.Updates.InstallCommand.ExecuteAsync(null);

        Assert.Empty(_ui.UpdateClient.Downloads);
        Assert.Equal(Newer.Page, Assert.Single(_ui.Shell.OpenedPages));
    }

    [Fact]
    public async Task Release_notes_open_the_release_page()
    {
        _ui.Updates.OpenReleasePageCommand.Execute(null);
        Assert.Equal(UpdateSource.ReleasesPage, _ui.Shell.OpenedPages[^1]);

        _ui.UpdateClient.Result = new(UpdateCheckStatus.Available, Newer);
        await _ui.Updates.CheckAsync(manual: false);
        _ui.Updates.OpenReleasePageCommand.Execute(null);
        Assert.Equal(Newer.Page, _ui.Shell.OpenedPages[^1]);
    }

    [Fact]
    public void Ayarlar_and_the_sidebar_share_one_update_service()
    {
        Assert.Same(_ui.Updates, _ui.Main.Updates);
        Assert.Same(_ui.Updates, _ui.Get<NsfCleaner.UI.ViewModels.SettingsViewModel>().Updates);
    }

    public void Dispose()
    {
        _ui.Dispose();
        GC.SuppressFinalize(this);
    }
}
