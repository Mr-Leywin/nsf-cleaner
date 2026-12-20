using System.Globalization;
using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NsfCleaner.Core.Updates;
using NsfCleaner.UI.ViewModels.Dialogs;
using Microsoft.Extensions.Logging;

namespace NsfCleaner.UI.Services;

public enum UpdateState
{
    /// <summary>Not checked in this session.</summary>
    Idle,
    Checking,
    UpToDate,
    Available,
    Downloading,
    Failed,
}

/// <summary>
/// "Is there a newer NSF Cleaner?" A few seconds after start (when allowed in the settings) it reads
/// GitHub's latest release; nothing about the user or the computer is sent. A newer release is shown in
/// the sidebar and in Ayarlar. "Güncelle" asks first, then downloads the exe, proves it is the published
/// file (size, SHA-256, product and version) and restarts into it. Nothing is installed without that click.
/// </summary>
public sealed partial class UpdateService : ObservableObject
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private readonly IUpdateClient _client;
    private readonly IAppUpdater _updater;
    private readonly SettingsService _settings;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly ScanWorkflow _workflow;
    private readonly CleanupRunner _runner;
    private readonly ILogger<UpdateService> _logger;
    private bool _announce;

    public UpdateService(
        IUpdateClient client,
        IAppUpdater updater,
        SettingsService settings,
        IDialogService dialogs,
        IShellService shell,
        ScanWorkflow workflow,
        CleanupRunner runner,
        ILogger<UpdateService> logger)
    {
        _client = client;
        _updater = updater;
        _settings = settings;
        _dialogs = dialogs;
        _shell = shell;
        _workflow = workflow;
        _runner = runner;
        _logger = logger;
        _settings.Changed += (_, _) => OnPropertyChanged(nameof(CheckAutomatically));
        _workflow.PropertyChanged += (_, _) => InstallCommand.NotifyCanExecuteChanged();
        _runner.PropertyChanged += (_, _) => InstallCommand.NotifyCanExecuteChanged();
    }

    public string CurrentVersionText => AppVersion.Text;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAvailable), nameof(IsBusy), nameof(ShowInSidebar), nameof(StatusText))]
    [NotifyCanExecuteChangedFor(nameof(CheckNowCommand), nameof(InstallCommand), nameof(SkipCommand))]
    public partial UpdateState State { get; private set; }

    /// <summary>The newest release found by the last check.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AvailableText), nameof(StatusText))]
    public partial ReleaseInfo? Release { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial string? Problem { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial DateTime? LastChecked { get; private set; }

    public bool IsAvailable => State == UpdateState.Available;

    public bool IsBusy => State is UpdateState.Checking or UpdateState.Downloading;

    /// <summary>The sidebar card: a release the user has not chosen to skip (or asked about by hand).</summary>
    public bool ShowInSidebar => IsAvailable && _announce;

    public string AvailableText => Release is null ? string.Empty : $"NSF Cleaner {Release.VersionText} hazır.";

    public string StatusText => State switch
    {
        UpdateState.Checking => "Güncellemeler denetleniyor…",
        UpdateState.Downloading => $"NSF Cleaner {Release?.VersionText} indiriliyor…",
        UpdateState.Available => $"Yeni sürüm var: NSF Cleaner {Release?.VersionText}{Published()}. Kullandığın sürüm {CurrentVersionText}.",
        UpdateState.UpToDate => $"Güncelsin: NSF Cleaner {CurrentVersionText} son sürüm.{Checked()}",
        UpdateState.Failed => $"Güncellemeler denetlenemedi: {Problem}.{Checked()}",
        _ => CheckAutomatically
            ? $"NSF Cleaner {CurrentVersionText}. Açılışta güncellemeler denetlenir."
            : $"NSF Cleaner {CurrentVersionText}. Otomatik denetim kapalı.",
    };

    /// <summary>Bound to the switch in Ayarlar.</summary>
    public bool CheckAutomatically
    {
        get => _settings.Current.Updates.CheckAutomatically;
        set
        {
            if (value != CheckAutomatically)
            {
                try
                {
                    _settings.Update(s => s with { Updates = s.Updates with { CheckAutomatically = value } });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "Update setting could not be saved");
                }

                OnPropertyChanged();
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    /// <summary>Called once by the app after the window opens: tidies up after an earlier update and checks when allowed.</summary>
    public async Task StartAsync(TimeSpan delay)
    {
        await Task.Delay(delay);
        _updater.CleanUpLeftovers();
        if (CheckAutomatically)
        {
            await CheckAsync(manual: false);
        }
    }

    public async Task CheckAsync(bool manual)
    {
        if (IsBusy)
        {
            return;
        }

        State = UpdateState.Checking;
        UpdateCheckResult result;
        try
        {
            result = await _client.CheckAsync(AppVersion.Current, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result = new UpdateCheckResult(UpdateCheckStatus.Failed, Problem: ex.Message);
        }

        LastChecked = DateTime.Now;
        Release = result.Release;
        Problem = result.Problem?.TrimEnd('.');
        _logger.LogInformation("Update check ({Manual}): {Status} {Version} {Problem}",
            manual ? "manual" : "on start", result.Status, result.Release?.VersionText, result.Problem);

        if (result.Status == UpdateCheckStatus.Available && result.Release is { } release)
        {
            _announce = manual || !string.Equals(_settings.Current.Updates.SkippedVersion, release.VersionText, StringComparison.Ordinal);
            State = UpdateState.Available;
        }
        else
        {
            State = result.Status == UpdateCheckStatus.Failed ? UpdateState.Failed : UpdateState.UpToDate;
        }
    }

    private bool CanCheck => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private Task CheckNowAsync() => CheckAsync(manual: true);

    private bool CanInstall => IsAvailable && !_workflow.IsRunning && !_runner.IsRunning;

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallAsync()
    {
        if (Release is not { } release || !CanInstall)
        {
            return;
        }

        if (!_updater.CanInstall(out var problem))
        {
            var open = await _dialogs.ShowAsync(new MessageDialogViewModel
            {
                Title = $"NSF Cleaner {release.VersionText}",
                Tone = DialogTone.Info,
                Message = problem ?? "Bu kopya kendini güncelleyemez.",
                PrimaryText = "Sürüm sayfasını aç",
                SecondaryText = "Kapat",
            });
            if (open == DialogChoice.Primary)
            {
                _shell.OpenWebPage(release.Page);
            }

            return;
        }

        var choice = await _dialogs.ShowAsync(new MessageDialogViewModel
        {
            Title = $"NSF Cleaner {release.VersionText} sürümüne güncelle",
            Tone = DialogTone.Info,
            Message = $"Yeni sürüm GitHub'dan indirilecek ({Size(release.ExecutableSize)}), doğrulanacak ve NSF Cleaner yeniden açılacak.",
            Bullets =
            [
                "İndirilen dosya, sürümde yayımlanan SHA-256 değeriyle karşılaştırılır; eşleşmezse hiçbir şey değişmez.",
                "Bu oturumdaki tarama sonuçları kapanır. Ayarların, istisnaların ve geçmişin korunur.",
                "Bir sorun çıkarsa kullandığın sürüm olduğu gibi kalır.",
            ],
            PrimaryText = "İndir ve güncelle",
            SecondaryText = "Vazgeç",
        });
        if (choice != DialogChoice.Primary)
        {
            return;
        }

        var target = Path.Combine(_updater.DownloadFolder, $"NSFCleaner-{release.VersionText}.exe");
        var dialog = new ProgressDialogViewModel
        {
            Title = $"NSF Cleaner {release.VersionText}",
            Message = "İndiriliyor…",
            Detail = $"0 B / {Size(release.ExecutableSize)}",
            Fraction = 0,
            StopMessage = "İndirme durduruluyor…",
        };
        var progress = new Progress<long>(done =>
        {
            dialog.Fraction = Math.Clamp((double)done / release.ExecutableSize, 0, 1);
            dialog.Detail = $"{Size(done)} / {Size(release.ExecutableSize)}";
        });

        State = UpdateState.Downloading;
        _dialogs.Show(dialog);
        string? failure = null;
        try
        {
            await _client.DownloadAsync(release, target, progress, dialog.StopToken);
            dialog.Message = "Doğrulandı. Yeni sürüm yerine konuyor…";
            dialog.Fraction = null;
            failure = _updater.InstallAndRestart(target, release.VersionText);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Update download stopped by the user");
        }
        catch (UpdateVerificationException ex)
        {
            _logger.LogWarning("Downloaded update rejected: {Reason}", ex.Message);
            failure = ex.Message;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Update download failed");
            failure = "İndirme tamamlanamadı: " + ex.Message;
        }
        finally
        {
            _dialogs.Close(dialog);
            State = UpdateState.Available;
        }

        if (failure is not null)
        {
            await _dialogs.ShowAsync(new MessageDialogViewModel
            {
                Title = "Güncelleme yapılamadı",
                Tone = DialogTone.Warning,
                Message = failure,
                Bullets = ["Kullandığın sürüm değişmedi.", "Daha sonra yeniden deneyebilir ya da yeni sürümü sürüm sayfasından indirebilirsin."],
                PrimaryText = "Tamam",
            });
        }
    }

    /// <summary>Do not announce this release on start again (a newer one is announced).</summary>
    [RelayCommand(CanExecute = nameof(IsAvailable))]
    private void Skip()
    {
        if (Release is not { } release)
        {
            return;
        }

        try
        {
            _settings.Update(s => s with { Updates = s.Updates with { SkippedVersion = release.VersionText } });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Skipped version could not be saved");
        }

        _announce = false;
        OnPropertyChanged(nameof(ShowInSidebar));
    }

    [RelayCommand]
    private void OpenReleasePage() => _shell.OpenWebPage(Release?.Page ?? UpdateSource.ReleasesPage);

    private string Published() =>
        Release?.PublishedAt is { } at ? $" ({at.ToLocalTime().ToString("d MMMM yyyy", Turkish)})" : string.Empty;

    private string Checked() =>
        LastChecked is { } at ? $" Son denetim: {at.ToString("HH:mm", Turkish)}." : string.Empty;

    private static string Size(long bytes) =>
        bytes >= 1024 * 1024
            ? (bytes / 1024d / 1024d).ToString("0.0", Turkish) + " MB"
            : bytes >= 1024 ? (bytes / 1024d).ToString("0", Turkish) + " KB" : bytes.ToString(Turkish) + " B";
}
