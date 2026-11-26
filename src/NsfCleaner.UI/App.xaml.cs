using System.IO;
using System.Windows;
using System.Windows.Threading;
using NsfCleaner.Core.Config;
using NsfCleaner.UI.Services;
using Microsoft.Extensions.DependencyInjection;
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
        Helpers.BindingErrorListener.Attach();

        _services = ConfigureServices(_paths);

        var elevation = _services.GetRequiredService<IElevationService>();
        Log.Information(
            "NSF Cleaner started on {OS} (64-bit process: {Is64Bit}, elevated: {Elevated})",
            Environment.OSVersion, Environment.Is64BitProcess, elevation.IsElevated);

        // Surface a corrupt or partly invalid settings file early (details are logged by the store).
        var settings = _services.GetRequiredService<SettingsService>().LoadResult;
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
        var services = AppServices.Create(paths);
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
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
