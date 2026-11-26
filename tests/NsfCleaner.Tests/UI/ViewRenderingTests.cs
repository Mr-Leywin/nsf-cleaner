using System.Windows;
using System.Windows.Controls;
using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Deletion;
using NsfCleaner.Core.Models;
using NsfCleaner.Tests.TestSupport;
using NsfCleaner.UI.Views;
using NsfCleaner.UI.ViewModels.Dialogs;
using NsfCleaner.UI.ViewModels.Results;

namespace NsfCleaner.Tests.UI;

/// <summary>
/// Builds the real views with the app's resources on an STA thread, binds them to a scanned
/// mock system and renders them off screen. Fails on any WPF binding error. With
/// NSFCLEANER_SNAPSHOT_DIR set, the images are saved for a look at the layout.
/// </summary>
public class ViewRenderingTests
{
    [Fact]
    public Task Dashboard_results_and_dialogs_render_without_binding_errors() => WpfHost.RunAsync(async () =>
    {
        WpfHost.TakeBindingErrors();
        Assert.IsNotType<NsfCleaner.UI.App>(Application.Current); // the app's startup must never run in tests
        using var ui = new UiHarness();
        Seed(ui);
        ui.RunningProcesses.Add("Discord");

        _ = ui.Main;
        ui.Dashboard.RefreshCommand.Execute(null);
        await ui.ScanAsync();

        var dashboard = new DashboardView { DataContext = ui.Dashboard };
        WpfHost.Save(WpfHost.Render(dashboard, 1240, 1180), "dashboard");

        // Results: every row type visible, an item selected for the details pane.
        ui.Results.ExpandAllCommand.Execute(null);
        var locked = ui.Results.AllLeaves.First(l => l.IsLocked);
        ui.Results.SelectedRow = locked;
        var results = new ResultsView { DataContext = ui.Results };
        WpfHost.Save(WpfHost.Render(results, 1240, 900), "results");

        foreach (var row in new object?[]
        {
            ui.Results.Rows.OfType<CategoryRow>().First(),
            ui.Results.Rows.OfType<LevelHeaderRow>().First(),
            ui.Results.Rows.OfType<DuplicateGroupRow>().FirstOrDefault(),
            ui.Results.Rows.OfType<KeeperRow>().FirstOrDefault(),
            ui.Results.AllLeaves.First(l => l.IsDuplicateCopy),
        })
        {
            ui.Results.SelectedRow = (ResultRow?)row;
            WpfHost.Render(results, 1240, 900);
        }

        // Dialogs, through the same data templates the app uses.
        var danger = new MessageDialogViewModel
        {
            Title = "Kalıcı silme",
            Tone = DialogTone.Danger,
            Message = "12 öğe (3,4 GB) Geri Dönüşüm Kutusuna gitmeden, kalıcı olarak silinecek. Bu işlem geri alınamaz.",
            Bullets = ["Tarayıcı önbellekleri: 4 öğe, 1,2 GB", "Geri Dönüşüm Kutusu boşaltılır: içindeki dosyalar da kalıcı olarak silinir."],
            AcknowledgementText = "Bu dosyaların kalıcı olarak silineceğini ve geri getirilemeyeceğini anlıyorum.",
            PrimaryText = "Kalıcı olarak sil",
            SecondaryText = "Vazgeç",
        };
        WpfHost.Save(WpfHost.Render(Dialog(danger), 760, 460), "dialog-permanent");

        var dryRun = await new CleanupExecutorForPreview(ui).RunAsync();
        WpfHost.Save(WpfHost.Render(Dialog(CleanupReportDialogViewModel.ForPreview(dryRun, null)), 860, 760), "dialog-preview");
        WpfHost.Save(WpfHost.Render(Dialog(new ProgressDialogViewModel { Title = "Temizleniyor", Message = @"C:\Users\me\AppData\Local\Temp", Fraction = 0.4, Detail = "4 / 10 öğe · 1,2 GB" }), 640, 220), "dialog-progress");

        // The whole window: sidebar, the results page and a dialog in the overlay above it.
        var window = new NsfCleaner.UI.MainWindow(ui.Main, new ShellRecycleBin());
        var root = (FrameworkElement)window.Content;
        window.Content = null;
        root.DataContext = ui.Main;
        ui.Main.Dialogs.Show(danger);
        WpfHost.Save(WpfHost.Render(root, 1280, 800), "window-with-dialog");
        ui.Main.Dialogs.Close(danger);
        window.Close();

        Assert.Empty(WpfHost.TakeBindingErrors());
    });

    [Fact]
    public Task Every_page_renders_in_the_window_at_1280_and_1440_without_binding_errors() => WpfHost.RunAsync(async () =>
    {
        WpfHost.TakeBindingErrors();
        using var ui = new UiHarness();
        Seed(ui);
        ui.Mock.CreateFile(@"Data\big\a.bin", new string('a', 300_000));
        ui.Mock.CreateFile(@"Data\small\c.bin", new string('c', 50_000));
        ui.Mock.CreateDirectory(@"Users\me\Games");

        // A history entry, a user rule and an opened folder, so every page has content.
        await ui.ScanAsync();
        ui.Dialogs.Answer = FakeDialogService.Accept;
        await ui.Results.CleanCommand.ExecuteAsync(null);
        ui.Get<NsfCleaner.UI.Services.ExclusionEditor>().AddPaths([ui.At(@"Users\me\Games")], Core.Exclusions.ExclusionMode.SkipScan);
        var disk = ui.Get<NsfCleaner.UI.ViewModels.DiskAnalysisViewModel>();
        disk.Rows.First(r => r.Name == "Data").IsExpanded = true;

        var window = new NsfCleaner.UI.MainWindow(ui.Main, new ShellRecycleBin());
        var root = (FrameworkElement)window.Content;
        window.Content = null;
        root.DataContext = ui.Main;

        foreach (var width in new[] { 1280, 1440 })
        {
            foreach (var page in ui.Main.Pages)
            {
                ui.Navigation.NavigateTo(page);
                WpfHost.Save(WpfHost.Render(root, width - 16, width == 1280 ? 760 : 860), $"page-{page.GetType().Name.Replace("ViewModel", string.Empty)}-{width}");
            }
        }

        window.Close();
        Assert.Empty(WpfHost.TakeBindingErrors());
    });

    private static FrameworkElement Dialog(DialogViewModel dialog) => new Border
    {
        Background = (System.Windows.Media.Brush)Application.Current.FindResource("Brush.Surface"),
        Padding = new Thickness(28, 24, 28, 24),
        Child = new ContentControl { Content = dialog },
    };

    private static void Seed(UiHarness ui)
    {
        FileAge.Set(ui.Mock.CreateFile(@"Users\me\AppData\Local\Temp\old.tmp", "old temp"), 3);
        ui.Mock.CreateFile(@"Users\me\AppData\Local\Google\Chrome\User Data\Default\Cache\Cache_Data\f_1", "cache");
        ui.Mock.CreateFile(@"Users\me\AppData\LocalLow\NVIDIA\PerDriverVersion\DXCache\s.bin", "shader");
        ui.Mock.CreateFile(@"Users\me\AppData\Roaming\discord\Cache\Cache_Data\d", "discord");
        ui.Mock.CreateFile(@"Users\me\Downloads\movie.mkv", "m" + new string('x', 2 * 1024 * 1024));
        ui.Mock.CreateFile(@"Users\me\Documents\holiday.mp4", "h" + new string('x', 2 * 1024 * 1024));
        var photo = new string('p', 4096);
        FileAge.Set(ui.Mock.CreateFile(@"Users\me\Pictures\trip\photo.jpg", photo), 30);
        ui.Mock.CreateFile(@"Users\me\Downloads\photo (1).jpg", photo);
        ui.Mock.CreateFile(@"Data\backup\photo.jpg", photo);
    }

    /// <summary>A dry run of the preselected items, for the preview dialog's content.</summary>
    private sealed class CleanupExecutorForPreview(UiHarness ui)
    {
        public Task<CleanupResult> RunAsync() =>
            ui.Get<CleanupExecutor>().ExecuteAsync(ui.Results.BuildPlan().ToRequest(dryRun: true), ui.Settings.Current);
    }
}
