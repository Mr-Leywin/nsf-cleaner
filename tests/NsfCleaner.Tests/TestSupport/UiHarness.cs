using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Config;
using NsfCleaner.Core.Deletion;
using NsfCleaner.Core.Drives;
using NsfCleaner.Core.Paths;
using NsfCleaner.Core.Updates;
using NsfCleaner.UI.Services;
using NsfCleaner.UI.ViewModels;
using NsfCleaner.UI.ViewModels.Dialogs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace NsfCleaner.Tests.TestSupport;

/// <summary>
/// The app's real service graph (<see cref="AppServices"/>) over a <see cref="MockSystem"/>
/// under %TEMP%. Everything that would touch the real machine is replaced: system paths,
/// the Recycle Bin (a fake that moves items into another temp folder), dialogs (answered by
/// <see cref="FakeDialogService.Answer"/>), Explorer, running programs, the drive list and the
/// administrator restart (a fake: tests never start an elevated process or close an app).
/// </summary>
internal sealed class UiHarness : IDisposable
{
    private readonly ServiceProvider _provider;

    /// <param name="prepare">Runs on the mock system before any service starts (e.g. to plant a settings file).</param>
    public UiHarness(Action<MockSystem>? prepare = null)
    {
        Mock = new MockSystem();
        prepare?.Invoke(Mock);
        Bin = new FakeShellRecycleBin();
        Dialogs = new FakeDialogService();
        Shell = new FakeShellService();
        RecycleBinInfo = new FakeRecycleBin();

        var services = AppServices.Create(new AppPaths(Mock.Paths.AppDataDirectory!));
        services.Replace(ServiceDescriptor.Singleton(Mock.Paths));
        services.Replace(ServiceDescriptor.Singleton<IShellRecycleBin>(Bin));
        services.Replace(ServiceDescriptor.Singleton<IRecycleBinStorage>(Bin));
        services.Replace(ServiceDescriptor.Singleton<IRecycleBinInfo>(_ => RecycleBinInfo));
        services.Replace(ServiceDescriptor.Singleton<IDialogService>(Dialogs));
        services.Replace(ServiceDescriptor.Singleton<IShellService>(Shell));
        services.Replace(ServiceDescriptor.Singleton<IRunningAppsDetector>(new RunningAppsDetector(name => RunningProcesses.Contains(name))));
        services.Replace(ServiceDescriptor.Singleton<IDriveSource>(new FakeDriveSource(Mock.RootPath)));
        services.Replace(ServiceDescriptor.Singleton<IInstalledSoftwareCatalog>(new FakeSoftwareCatalog()));
        services.Replace(ServiceDescriptor.Singleton<IElevationService>(Elevation));
        services.Replace(ServiceDescriptor.Singleton<IUpdateClient>(UpdateClient));
        services.Replace(ServiceDescriptor.Singleton<IAppUpdater>(Updater));
        _provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        // Small thresholds so tiny mock files show up as large files and duplicates.
        Settings.Update(s => s with
        {
            Scan = s.Scan with { LargeFileThresholdMb = 1, StaleFileMinSizeMb = 1, DuplicateMinSizeKb = 1 },
        });
        Dialogs.FolderToPick = Mock.RootPath;
    }

    public MockSystem Mock { get; }

    public FakeShellRecycleBin Bin { get; }

    public FakeDialogService Dialogs { get; }

    public FakeShellService Shell { get; }

    public FakeRecycleBin RecycleBinInfo { get; set; }

    /// <summary>Set <see cref="FakeElevationService.IsElevated"/> before the first view-model is used.</summary>
    public FakeElevationService Elevation { get; } = new();

    /// <summary>Stands in for GitHub: tests never touch the network.</summary>
    public FakeUpdateClient UpdateClient { get; } = new();

    /// <summary>Stands in for the exe swap and restart: tests never replace or start an exe.</summary>
    public FakeAppUpdater Updater { get; } = new();

    public UpdateService Updates => Get<UpdateService>();

    public AppPaths AppPaths => Get<AppPaths>();

    /// <summary>Process names the fake process list reports as running.</summary>
    public HashSet<string> RunningProcesses { get; } = new(StringComparer.OrdinalIgnoreCase);

    public SettingsService Settings => Get<SettingsService>();

    public MainViewModel Main => Get<MainViewModel>();

    public DashboardViewModel Dashboard => Get<DashboardViewModel>();

    public ResultsViewModel Results => Get<ResultsViewModel>();

    public INavigationService Navigation => Get<INavigationService>();

    public ScanWorkflow Workflow => Get<ScanWorkflow>();

    public T Get<T>()
        where T : notnull => _provider.GetRequiredService<T>();

    /// <summary>Scans the whole mock system through the dashboard's "Klasör tara" button.</summary>
    public async Task ScanAsync()
    {
        _ = Main; // opens the dashboard like the app does
        await Dashboard.ScanFolderCommand.ExecuteAsync(null);
        Assert.Equal(WorkflowState.Finished, Workflow.State);
    }

    public string At(string relative) => Mock.At(relative);

    public void Dispose()
    {
        Dashboard.OnNavigatedFrom();
        _provider.Dispose();
        Bin.Dispose();
        Updater.Dispose();
        Mock.Dispose();
    }
}

/// <summary>Answers dialogs without showing them and records what was asked.</summary>
internal sealed class FakeDialogService : IDialogService
{
    public List<DialogViewModel> Shown { get; } = [];

    /// <summary>How each awaited dialog is answered; the default declines everything.</summary>
    public Func<DialogViewModel, DialogChoice> Answer { get; set; } = _ => DialogChoice.Secondary;

    public string? FolderToPick { get; set; }

    public List<string> FoldersToPick { get; } = [];

    public List<string> FilesToPick { get; } = [];

    public IEnumerable<T> OfType<T>() => Shown.OfType<T>();

    public Task<DialogChoice> ShowAsync(DialogViewModel dialog)
    {
        Shown.Add(dialog);
        var choice = Answer(dialog);
        if (choice == DialogChoice.Primary && dialog is MessageDialogViewModel { HasAcknowledgement: true, IsAcknowledged: false })
        {
            choice = DialogChoice.None; // the button is disabled until the box is ticked
        }

        dialog.Close(choice);
        return Task.FromResult(choice);
    }

    public void Show(DialogViewModel dialog) => Shown.Add(dialog);

    public void Close(DialogViewModel dialog) => dialog.Close(DialogChoice.None);

    public string? PickFolder(string title) => FolderToPick;

    public IReadOnlyList<string> PickFolders(string title) => [.. FoldersToPick];

    public IReadOnlyList<string> PickFiles(string title) => [.. FilesToPick];

    /// <summary>Answers "go ahead" everywhere, ticking acknowledgement boxes.</summary>
    public static DialogChoice Accept(DialogViewModel dialog)
    {
        if (dialog is MessageDialogViewModel { HasAcknowledgement: true } message)
        {
            message.IsAcknowledged = true;
        }

        return dialog is MessageDialogViewModel { Title: "Açık programlar var" } ? DialogChoice.Secondary : DialogChoice.Primary;
    }
}

/// <summary>Stands in for the UAC restart: records the attempt, starts nothing, closes nothing.</summary>
internal sealed class FakeElevationService : IElevationService
{
    public bool IsElevated { get; set; }

    public ElevationRestart Result { get; set; } = ElevationRestart.Cancelled;

    public int Attempts { get; private set; }

    public ElevationRestart RestartElevated(out string? error)
    {
        Attempts++;
        error = Result == ElevationRestart.Failed ? "test" : null;
        return Result;
    }
}

internal sealed class FakeShellService : IShellService
{
    public List<string> Shown { get; } = [];

    public string? Clipboard { get; private set; }

    public int RecycleBinOpened { get; private set; }

    public List<string> OpenedFolders { get; } = [];

    public void OpenFolder(string folder) => OpenedFolders.Add(folder);

    public void ShowInExplorer(string path) => Shown.Add(path);

    public void OpenRecycleBin() => RecycleBinOpened++;

    public void CopyToClipboard(string text) => Clipboard = text;

    public List<Uri> OpenedPages { get; } = [];

    public void OpenWebPage(Uri page) => OpenedPages.Add(page);
}

/// <summary>A GitHub that answers what the test says; downloads write <see cref="Payload"/>.</summary>
internal sealed class FakeUpdateClient : IUpdateClient
{
    public UpdateCheckResult Result { get; set; } = new(UpdateCheckStatus.UpToDate);

    public int Checks { get; private set; }

    public byte[] Payload { get; set; } = [1, 2, 3];

    /// <summary>Thrown by the download instead of writing the file.</summary>
    public Exception? DownloadError { get; set; }

    public List<string> Downloads { get; } = [];

    public Task<UpdateCheckResult> CheckAsync(Version current, CancellationToken cancellationToken)
    {
        Checks++;
        return Task.FromResult(Result);
    }

    public Task DownloadAsync(ReleaseInfo release, string targetFile, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        Downloads.Add(targetFile);
        if (DownloadError is not null)
        {
            throw DownloadError;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
        File.WriteAllBytes(targetFile, Payload);
        progress?.Report(Payload.Length);
        return Task.CompletedTask;
    }

    public static ReleaseInfo Release(string version) => new(
        Version.Parse(version + ".0"),
        "v" + version,
        "NSF Cleaner " + version,
        "notes",
        new Uri($"https://github.com/Mr-Leywin/nsf-cleaner/releases/tag/v{version}"),
        new Uri($"https://github.com/Mr-Leywin/nsf-cleaner/releases/download/v{version}/NSFCleaner.exe"),
        3,
        new Uri($"https://github.com/Mr-Leywin/nsf-cleaner/releases/download/v{version}/NSFCleaner.exe.sha256"),
        new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero));
}

/// <summary>Records install requests; replaces nothing, starts nothing, closes nothing.</summary>
internal sealed class FakeAppUpdater : IAppUpdater, IDisposable
{
    private readonly TempDirectory _downloads = new();

    public string DownloadFolder => _downloads.Path;

    public string? CannotInstall { get; set; }

    public string? InstallError { get; set; }

    public List<(string File, string Version, byte[] Content)> Installs { get; } = [];

    public int CleanUps { get; private set; }

    public bool CanInstall(out string? problem)
    {
        problem = CannotInstall;
        return problem is null;
    }

    public string? InstallAndRestart(string downloadedExe, string version)
    {
        Installs.Add((downloadedExe, version, File.ReadAllBytes(downloadedExe)));
        return InstallError;
    }

    public void CleanUpLeftovers() => CleanUps++;

    public void Dispose() => _downloads.Dispose();
}

/// <summary>One fixed drive whose "root" is the mock system (nothing outside it is ever scanned).</summary>
internal sealed class FakeDriveSource(string root) : IDriveSource
{
    public IReadOnlyList<DriveDescriptor> GetDrives() =>
    [
        new DriveDescriptor
        {
            Root = root,
            Label = "Mock",
            DriveType = DriveType.Fixed,
            TotalBytes = 512L * 1024 * 1024 * 1024,
            FreeBytes = 60L * 1024 * 1024 * 1024,
            IsSystemDrive = true,
            MediaKind = StorageMediaKind.Ssd,
            BusKind = StorageBusKind.Nvme,
            Model = "Mock NVMe",
        },
    ];
}
