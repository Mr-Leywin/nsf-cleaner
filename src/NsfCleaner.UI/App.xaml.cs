using System.IO;
using System.Windows;
using System.Windows.Threading;
using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Config;
using NsfCleaner.Core.Deletion;
using NsfCleaner.Core.Drives;
using NsfCleaner.Core.Paths;
using NsfCleaner.Core.Protection;
using NsfCleaner.Core.Scanning;
using NsfCleaner.UI.Services;
using NsfCleaner.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;

namespace NsfCleaner.UI;

public partial class App : Application
{
    private ServiceProvider? _services;
    private AppPaths? _paths;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _paths = AppPaths.CreateDefault();
        ConfigureLogging(_paths);
        RegisterGlobalExceptionHandlers();

        _services = ConfigureServices(_paths);

        var elevation = _services.GetRequiredService<IElevationService>();
        Log.Information(
            "NSF Cleaner started on {OS} (64-bit process: {Is64Bit}, elevated: {Elevated})",
            Environment.OSVersion, Environment.Is64BitProcess, elevation.IsElevated);

        // Surface a corrupt or partly invalid settings file early (details are logged by the store).
        var settings = _services.GetRequiredService<SettingsStore>().Load();
        if (settings.WasReset || settings.Issues.Count > 0)
        {
            Log.Warning("Settings loaded with {IssueCount} issue(s); reset: {WasReset}", settings.Issues.Count, settings.WasReset);
        }

        var window = _services.GetRequiredService<MainWindow>();
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Information("NSF Cleaner exiting with code {ExitCode}", e.ApplicationExitCode);
        _services?.Dispose();
        Log.CloseAndFlush();
        base.OnExit(e);
    }

    private static ServiceProvider ConfigureServices(AppPaths paths)
    {
        var services = new ServiceCollection();

        services.AddLogging(builder => builder.ClearProviders().AddSerilog(dispose: false));
        services.AddSingleton(paths);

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
        services.AddSingleton<CleanupExecutor>();

        services.AddSingleton<IElevationService, ElevationService>();
        services.AddSingleton<INavigationService, NavigationService>();

        // Sidebar order follows registration order.
        AddPage<DashboardViewModel>(services);
        AddPage<ResultsViewModel>(services);
        AddPage<DiskAnalysisViewModel>(services);
        AddPage<ExclusionsViewModel>(services);
        AddPage<HistoryViewModel>(services);
        AddPage<SettingsViewModel>(services);

        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
    }

    private static void AddPage<TPage>(IServiceCollection services)
        where TPage : PageViewModel
    {
        services.AddSingleton<TPage>();
        services.AddSingleton<PageViewModel>(sp => sp.GetRequiredService<TPage>());
    }

    private static void ConfigureLogging(AppPaths paths)
    {
        var configuration = new LoggerConfiguration()
            .MinimumLevel.Information()
            .Enrich.FromLogContext();

        try
        {
            paths.EnsureCreated();
            configuration.WriteTo.File(
                Path.Combine(paths.LogDirectory, "nsfcleaner-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Logging must never stop the app from starting.
            System.Diagnostics.Debug.WriteLine($"File logging disabled: {ex.Message}");
        }

        Log.Logger = configuration.CreateLogger();
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Fatal(args.ExceptionObject as Exception, "Unhandled exception (terminating: {IsTerminating})", args.IsTerminating);

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error(args.Exception, "Unobserved task exception");
            args.SetObserved();
        };
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Unhandled UI exception");

        var logHint = _paths is null ? string.Empty : $"\n\nGünlük klasörü: {_paths.LogDirectory}";
        MessageBox.Show(
            $"Beklenmeyen bir hata oluştu. Ayrıntılar günlük dosyasına yazıldı.\n\n{e.Exception.Message}{logHint}",
            "NSF Cleaner",
            MessageBoxButton.OK,
            MessageBoxImage.Error);

        e.Handled = true;
    }
}
