using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Config;
using NsfCleaner.Core.Deletion;
using NsfCleaner.Core.Drives;
using NsfCleaner.Core.Paths;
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
/// <see cref="Answer"/>), Explorer, running programs and the drive list.
/// </summary>
internal sealed class UiHarness : IDisposable
{
    private readonly ServiceProvider _provider;

    public UiHarness()
    {
        Mock = new MockSystem();
        Bin = new FakeShellRecycleBin();
        Dialogs = new FakeDialogService();
        Shell = new FakeShellService();
        RecycleBinInfo = new FakeRecycleBin();

        var services = AppServices.Create(new AppPaths(Mock.Paths.AppDataDirectory!));
        services.Replace(ServiceDescriptor.Singleton(Mock.Paths));
        services.Replace(ServiceDescriptor.Singleton<IShellRecycleBin>(Bin));
        services.Replace(ServiceDescriptor.Singleton<IRecycleBinInfo>(_ => RecycleBinInfo));
        services.Replace(ServiceDescriptor.Singleton<IDialogService>(Dialogs));
        services.Replace(ServiceDescriptor.Singleton<IShellService>(Shell));
        services.Replace(ServiceDescriptor.Singleton<IRunningAppsDetector>(new RunningAppsDetector(name => RunningProcesses.Contains(name))));
        services.Replace(ServiceDescriptor.Singleton<IDriveSource>(new FakeDriveSource(Mock.RootPath)));
        services.Replace(ServiceDescriptor.Singleton<IInstalledSoftwareCatalog>(new FakeSoftwareCatalog()));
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

internal sealed class FakeShellService : IShellService
{
    public List<string> Shown { get; } = [];

    public string? Clipboard { get; private set; }

    public int RecycleBinOpened { get; private set; }

    public void ShowInExplorer(string path) => Shown.Add(path);

    public void OpenRecycleBin() => RecycleBinOpened++;

    public void CopyToClipboard(string text) => Clipboard = text;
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
