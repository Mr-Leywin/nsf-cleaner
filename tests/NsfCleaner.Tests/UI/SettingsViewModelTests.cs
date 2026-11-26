using NsfCleaner.Core.Config;
using NsfCleaner.Core.Exclusions;
using NsfCleaner.Tests.TestSupport;
using NsfCleaner.UI.Services;
using NsfCleaner.UI.ViewModels;
using NsfCleaner.UI.ViewModels.Dialogs;

namespace NsfCleaner.Tests.UI;

/// <summary>Settings and the administrator restart; the settings file is the mock system's own.</summary>
public class SettingsViewModelTests : IDisposable
{
    private readonly UiHarness _ui = new();

    private SettingsViewModel Page => _ui.Get<SettingsViewModel>();

    public void Dispose() => _ui.Dispose();

    [Fact]
    public void A_valid_threshold_is_saved_at_once_and_an_invalid_one_is_explained()
    {
        var large = Field("Büyük dosya sınırı");

        large.Text = "750";
        Assert.Equal(750, Saved().Scan.LargeFileThresholdMb);
        Assert.Null(large.Error);
        Assert.Contains("Kaydedildi", Page.StatusMessage);

        large.Text = "0";
        Assert.NotNull(large.Error);
        large.Text = "abc";
        Assert.Contains("1 ile 1.048.576 arasında", large.Error);
        Assert.Equal(750, Saved().Scan.LargeFileThresholdMb);

        Field("Eski indirme süresi").Text = "3650";
        Assert.Equal(3650, Saved().Scan.OldDownloadAgeDays);
        Field("Eski indirme süresi").Text = "3651";
        Assert.Equal(3650, Saved().Scan.OldDownloadAgeDays);
    }

    [Fact]
    public void Deleting_caches_permanently_is_off_by_default_and_asks_before_turning_on()
    {
        Assert.False(Page.DeleteCachesPermanentlySwitch);

        Page.DeleteCachesPermanentlySwitch = true; // declined
        Assert.False(Saved().Cleanup.DeleteCachesPermanently);
        Assert.False(Page.DeleteCachesPermanentlySwitch);
        Assert.Equal(DialogTone.Warning, Assert.Single(_ui.Dialogs.OfType<MessageDialogViewModel>()).Tone);

        _ui.Dialogs.Answer = FakeDialogService.Accept;
        Page.DeleteCachesPermanentlySwitch = true;
        Assert.True(Saved().Cleanup.DeleteCachesPermanently);
        Assert.True(_ui.Results.CachesPermanently); // the results bar starts from the new default
        Assert.Contains("Seviye 1-2 öğeler kalıcı silinir", _ui.Results.ModeHint);

        _ui.Dialogs.Shown.Clear();
        Page.DeleteCachesPermanentlySwitch = false; // turning it off never asks
        Assert.False(Saved().Cleanup.DeleteCachesPermanently);
        Assert.Empty(_ui.Dialogs.Shown);
    }

    [Fact]
    public void The_default_delete_mode_follows_through_to_the_results_bar()
    {
        Page.IsPermanentDefault = true;

        Assert.Equal(DeleteMode.Permanent, Saved().Cleanup.DefaultMode);
        Assert.True(_ui.Results.IsPermanentMode);

        Page.IsRecycleDefault = true;
        Assert.True(_ui.Results.IsRecycleMode);
    }

    [Fact]
    public async Task Resetting_restores_thresholds_and_options_but_keeps_exclusions()
    {
        _ui.Get<ExclusionEditor>().Add(ExclusionKind.Extension, ".mkv", ExclusionMode.LockDeletion);
        Field("Büyük dosya sınırı").Text = "9";
        Page.IsPermanentDefault = true;
        _ui.Dialogs.Answer = FakeDialogService.Accept;

        await Page.ResetToDefaultsCommand.ExecuteAsync(null);

        var saved = Saved();
        Assert.Equal(new ScanSettings(), saved.Scan);
        Assert.Equal(new CleanupSettings(), saved.Cleanup);
        Assert.Single(saved.Exclusions.UserRules);
        Assert.Equal("500", Field("Büyük dosya sınırı").Text);
    }

    [Fact]
    public void Folder_buttons_open_the_apps_own_folders()
    {
        Page.OpenDataFolderCommand.Execute(null);
        Page.OpenLogFolderCommand.Execute(null);
        Page.OpenHistoryFolderCommand.Execute(null);

        Assert.Equal([_ui.AppPaths.RootDirectory, _ui.AppPaths.LogDirectory, _ui.AppPaths.HistoryDirectory], _ui.Shell.OpenedFolders);
        Assert.All(_ui.Shell.OpenedFolders, f => Assert.StartsWith(_ui.Mock.RootPath, f, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Restarting_as_administrator_explains_first_and_reports_a_declined_prompt()
    {
        Assert.False(Page.IsElevated);
        Assert.True(Page.CanRestartElevated);

        await Page.RestartElevatedCommand.ExecuteAsync(null); // "Vazgeç"
        Assert.Equal(0, _ui.Elevation.Attempts);

        _ui.Dialogs.Answer = FakeDialogService.Accept;
        await Page.RestartElevatedCommand.ExecuteAsync(null); // UAC declined (fake)
        Assert.Equal(1, _ui.Elevation.Attempts);
        Assert.Contains("izni verilmedi", Page.StatusMessage);

        _ui.Elevation.Result = ElevationRestart.Started;
        await _ui.Main.RestartElevatedCommand.ExecuteAsync(null); // the same flow from the sidebar
        Assert.Equal(2, _ui.Elevation.Attempts);
        Assert.Null(_ui.Main.ElevationMessage);
    }

    [Fact]
    public async Task An_elevated_session_says_so_and_offers_no_restart()
    {
        using var ui = new UiHarness();
        ui.Elevation.IsElevated = true;

        Assert.Equal("NSF Cleaner (Yönetici)", ui.Main.WindowTitle);
        Assert.True(ui.Get<SettingsViewModel>().IsElevated);
        Assert.False(ui.Get<SettingsViewModel>().CanRestartElevated);
        await ui.Main.RestartElevatedCommand.ExecuteAsync(null);
        Assert.Equal(0, ui.Elevation.Attempts);
    }

    [Fact]
    public void A_corrupt_settings_file_is_reported_on_the_page()
    {
        using var ui = new UiHarness(mock => File.WriteAllText(Path.Combine(mock.Paths.AppDataDirectory!, "settings.json"), "{ not json"));

        Assert.Contains("yedeklendi", ui.Get<SettingsViewModel>().LoadNotice);
    }

    private NsfCleaner.UI.ViewModels.Settings.SettingFieldViewModel Field(string label) => Page.Fields.Single(f => f.Label == label);

    private AppSettings Saved() => _ui.Get<SettingsStore>().Load().Settings;
}
