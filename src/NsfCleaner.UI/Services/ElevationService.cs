using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Windows;
using Microsoft.Extensions.Logging;

namespace NsfCleaner.UI.Services;

public enum ElevationRestart
{
    /// <summary>The elevated copy started; this one is closing.</summary>
    Started,

    /// <summary>The user said no in the UAC prompt.</summary>
    Cancelled,

    Failed,
}

/// <summary>Reports whether the app runs with administrator rights and restarts it with them.</summary>
public interface IElevationService
{
    bool IsElevated { get; }

    /// <summary>Starts an elevated copy (UAC prompt) and, when it starts, closes this one.</summary>
    ElevationRestart RestartElevated(out string? error);
}

/// <inheritdoc cref="IElevationService" />
public sealed class ElevationService(ILogger<ElevationService> logger) : IElevationService
{
    private const int ErrorCancelled = 1223; // the user declined the UAC prompt

    public bool IsElevated { get; } = DetectElevation();

    public ElevationRestart RestartElevated(out string? error)
    {
        error = null;
        var executable = Environment.ProcessPath;
        if (string.IsNullOrEmpty(executable))
        {
            error = "Uygulamanın dosya yolu bulunamadı.";
            return ElevationRestart.Failed;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo(executable)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = AppContext.BaseDirectory,
            });
            logger.LogInformation("Restarting elevated");
            Application.Current?.Shutdown();
            return ElevationRestart.Started;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return ElevationRestart.Cancelled;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            logger.LogWarning(ex, "Elevated restart failed");
            error = ex.Message;
            return ElevationRestart.Failed;
        }
    }

    private static bool DetectElevation()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
