using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Config;
using NsfCleaner.Core.Deletion;
using NsfCleaner.Core.Drives;
using NsfCleaner.Core.Paths;
using NsfCleaner.Core.Protection;
using NsfCleaner.Core.Scanning;
using NsfCleaner.Core.Updates;
using NsfCleaner.UI.Services.Logging;
using NsfCleaner.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;

namespace NsfCleaner.UI.Services;

/// <summary>
/// The app's service registrations in one place. Tests use the same graph and replace only
/// what touches the real system (paths, Recycle Bin, dialogs, Explorer, processes, drives).
/// </summary>
public static class AppServices
{
    /// <param name="logHealth">State of the log file (the app's); tests get one that reports no file logging.</param>
    public static ServiceCollection Create(AppPaths paths, LogHealth? logHealth = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var services = new ServiceCollection();

        services.AddLogging(builder => builder.ClearProviders().AddSerilog(dispose: false));
        services.AddSingleton(paths);
        services.AddSingleton(logHealth ?? new LogHealth());

        // Core
        services.AddSingleton(sp => SystemPaths.Detect(sp.GetRequiredService<AppPaths>()));
        services.AddSingleton<ProtectionGuard>();
        services.AddSingleton<SettingsStore>();
        services.AddSingleton<DriveDetector>();
        services.AddSingleton<ScanEngine>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IInstalledSoftwareCatalog, InstalledSoftwareCatalog>();
        services.AddSingleton<IRecycleBinInfo, ShellRecycleBinInfo>();
        services.AddSingleton<CleanupAnalyzer>();
        services.AddSingleton<ShellRecycleBin>();
        services.AddSingleton<IShellRecycleBin>(sp => sp.GetRequiredService<ShellRecycleBin>());
        services.AddSingleton<IRecycleBinStorage, WindowsRecycleBinStorage>();
        services.AddSingleton<CleanupExecutor>();

        // UI services
        services.AddSingleton<IElevationService, ElevationService>();
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<SettingsService>();
        services.AddSingleton<ThemeService>();
        services.AddSingleton<DialogHost>();
        services.AddSingleton<IDialogService>(sp => sp.GetRequiredService<DialogHost>());
        services.AddSingleton<IShellService, ShellService>();
        services.AddSingleton<IRunningAppsDetector, RunningAppsDetector>();
        services.AddSingleton<IDriveSource, SystemDriveSource>();
        services.AddSingleton<ScanWorkflow>();
        services.AddSingleton<CleanupRunner>();
        services.AddSingleton<ExclusionEditor>();
        services.AddSingleton<AdminRestartFlow>();
        services.AddSingleton<IUpdateClient>(_ => new UpdateClient(userAgentVersion: AppVersion.Text));
        services.AddSingleton<IAppUpdater, AppUpdater>();
        services.AddSingleton<UpdateService>();

        // Sidebar order follows registration order.
        AddPage<DashboardViewModel>(services);
        AddPage<ResultsViewModel>(services);
        AddPage<DiskAnalysisViewModel>(services);
        AddPage<ExclusionsViewModel>(services);
        AddPage<HistoryViewModel>(services);
        AddPage<AppearanceViewModel>(services);
        AddPage<SettingsViewModel>(services);

        services.AddSingleton<MainViewModel>();
        return services;
    }

    private static void AddPage<TPage>(IServiceCollection services)
        where TPage : PageViewModel
    {
        services.AddSingleton<TPage>();
        services.AddSingleton<PageViewModel>(sp => sp.GetRequiredService<TPage>());
    }
}
