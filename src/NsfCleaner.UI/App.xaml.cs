using System.IO;
using System.Windows;
using System.Windows.Threading;
using NsfCleaner.Core.Config;
using NsfCleaner.UI.Services;
using NsfCleaner.UI.Services.Logging;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Debugging;

namespace NsfCleaner.UI;

public partial class App : Application
{
    private ServiceProvider? _services;
    private AppPaths? _paths;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _paths = AppPaths.CreateDefault();
        var logHealth = ConfigureLogging(_paths);
        RegisterGlobalExceptionHandlers();
        Helpers.BindingErrorListener.Attach();

        _services = ConfigureServices(_paths, logHealth);

        var elevation = _services.GetRequiredService<IElevationService>();
        Log.Information(
            "NSF Cleaner {Version} started on {OS} (64-bit process: {Is64Bit}, elevated: {Elevated}) from {ProcessPath}",
            typeof(App).Assembly.GetName().Version?.ToString(3), Environment.OSVersion, Environment.Is64BitProcess, elevation.IsElevated, Environment.ProcessPath);
        if (logHealth.HasProblem)
        {
            Log.Warning("Log file problem: {Problem} {Detail}", logHealth.Problem, logHealth.Detail);
        }

        // Surface a corrupt or partly invalid settings file early (details are logged by the store).
        var settings = _services.GetRequiredService<SettingsService>().LoadResult;
        if (settings.WasReset || settings.Issues.Count > 0)
        {
            Log.Warning("Settings loaded with {IssueCount} issue(s); reset: {WasReset}", settings.Issues.Count, settings.WasReset);
        }

        // Before the first window exists, so it opens in the saved theme.
        _services.GetRequiredService<ThemeService>().Start();

        var window = _services.GetRequiredService<MainWindow>();
        MainWindow = window;
        window.Show();

        // A few seconds after the window is up, so the check never slows the start.
        _ = _services.GetRequiredService<UpdateService>().StartAsync(TimeSpan.FromSeconds(4));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Information("NSF Cleaner exiting with code {ExitCode}", e.ApplicationExitCode);
        _services?.Dispose();
        Log.CloseAndFlush();
        base.OnExit(e);
    }

    private static ServiceProvider ConfigureServices(AppPaths paths, LogHealth logHealth)
    {
        var services = AppServices.Create(paths, logHealth);
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
    }

    /// <summary>
    /// Opens the log file before anything else happens. A log that cannot be written never stops
    /// the app, but it is no longer silent: <see cref="LogHealth"/> tells the UI.
    /// </summary>
    private static LogHealth ConfigureLogging(AppPaths paths)
    {
        var health = new LogHealth();
        string? setupProblem = null;
        try
        {
            paths.EnsureCreated();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            setupProblem = ex.Message; // the sink tries the folder again and reports what it finds
        }

        SelfLog.Enable(message =>
        {
            health.ReportInternalError(message);
            System.Diagnostics.Debug.WriteLine(message);
        });

        var fallback = Path.Combine(Path.GetTempPath(), AppPaths.AppFolderName, "logs");
        var sink = new ResilientFileSink([paths.LogDirectory, fallback], health);
        sink.Open();

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .Enrich.FromLogContext()
            .WriteTo.Sink(sink)
            .CreateLogger();

        if (setupProblem is not null)
        {
            Log.Warning("Data folders could not be created: {Problem}", setupProblem);
        }

        return health;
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
