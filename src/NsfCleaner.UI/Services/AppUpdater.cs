using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using NsfCleaner.Core.Updates;
using Microsoft.Extensions.Logging;

namespace NsfCleaner.UI.Services;

/// <summary>The app's own version, without the "+commit" suffix.</summary>
public static class AppVersion
{
    public static Version Current { get; } = Read();

    public static string Text => UpdateVersions.Format(Current);

    private static Version Read()
    {
        var text = typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var plus = text?.IndexOf('+') ?? -1;
        return UpdateVersions.TryParse(plus >= 0 ? text![..plus] : text, out var version)
            ? version
            : UpdateVersions.Normalize(typeof(AppVersion).Assembly.GetName().Version ?? new Version(0, 0, 0));
    }
}

/// <summary>The part of an update that touches the running app: its exe, the swap and the restart.</summary>
public interface IAppUpdater
{
    /// <summary>Where a downloaded release waits until it is installed.</summary>
    string DownloadFolder { get; }

    /// <summary>Only the published single-file exe replaces itself; a build from source does not.</summary>
    bool CanInstall(out string? problem);

    /// <summary>Puts the verified exe in place, starts it and closes this app. Returns why it did not, or <c>null</c>.</summary>
    string? InstallAndRestart(string downloadedExe, string version);

    /// <summary>Removes what an earlier update left (the old exe once it is no longer running, downloads).</summary>
    void CleanUpLeftovers();
}

/// <inheritdoc cref="IAppUpdater" />
public sealed class AppUpdater(ILogger<AppUpdater> logger) : IAppUpdater
{
    public string DownloadFolder { get; } = Path.Combine(Path.GetTempPath(), Core.Config.AppPaths.AppFolderName, "update");

    /// <summary>The running exe, when this is the single-file published app (its assemblies have no file of their own).</summary>
    private static string? Executable =>
        string.IsNullOrEmpty(typeof(AppUpdater).Assembly.Location) && Environment.ProcessPath is { } path
        && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? path
            : null;

    public bool CanInstall(out string? problem)
    {
        if (Executable is not { } exe)
        {
            problem = "Bu kopya kaynak koddan çalışıyor; kendini güncelleyemez. Yeni sürümü sürüm sayfasından indir.";
            return false;
        }

        return ExecutableSwap.CanReplace(exe, out problem);
    }

    public string? InstallAndRestart(string downloadedExe, string version)
    {
        if (Executable is not { } exe)
        {
            return "Bu kopya kendini güncelleyemez.";
        }

        try
        {
            var old = ExecutableSwap.Replace(exe, downloadedExe);
            logger.LogInformation("Updated {Exe} to {Version}; the previous file is {Old} until the next start", exe, version, old);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Update could not replace {Exe}", exe);
            return $"Yeni sürüm yerine konamadı; mevcut sürüm olduğu gibi duruyor. ({ex.Message})";
        }

        TryDelete(downloadedExe);
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exe)!,
            });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            logger.LogWarning(ex, "Updated app could not be started");
            return $"NSF Cleaner {version} kuruldu ama otomatik açılamadı. Programı kapatıp yeniden aç.";
        }

        logger.LogInformation("Restarting into version {Version}", version);
        Application.Current?.Shutdown();
        return null;
    }

    public void CleanUpLeftovers()
    {
        try
        {
            if (Executable is { } exe)
            {
                var removed = ExecutableSwap.CleanUpLeftovers(exe);
                if (removed > 0)
                {
                    logger.LogInformation("Removed {Count} file(s) left by the last update", removed);
                }
            }

            if (Directory.Exists(DownloadFolder))
            {
                foreach (var file in Directory.EnumerateFiles(DownloadFolder))
                {
                    TryDelete(file);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Update leftovers could not be removed");
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // still in use; the next start tries again
        }
    }
}
