using System.Diagnostics;
using System.IO;
using System.Windows;
using NsfCleaner.Core.Drives;
using Microsoft.Extensions.Logging;

namespace NsfCleaner.UI.Services;

/// <summary>The drives shown on the dashboard.</summary>
public interface IDriveSource
{
    IReadOnlyList<DriveDescriptor> GetDrives();
}

/// <inheritdoc cref="IDriveSource" />
public sealed class SystemDriveSource(DriveDetector detector) : IDriveSource
{
    public IReadOnlyList<DriveDescriptor> GetDrives() => detector.GetDrives();
}

/// <summary>Explorer and clipboard actions.</summary>
public interface IShellService
{
    /// <summary>Opens Explorer with the item selected (or its nearest existing parent folder).</summary>
    void ShowInExplorer(string path);

    void OpenRecycleBin();

    /// <summary>Opens a folder in Explorer.</summary>
    void OpenFolder(string folder);

    void CopyToClipboard(string text);

    /// <summary>Opens an https page in the default browser (the release notes).</summary>
    void OpenWebPage(Uri page);
}

/// <inheritdoc cref="IShellService" />
public sealed class ShellService(ILogger<ShellService> logger) : IShellService
{
    public void ShowInExplorer(string path)
    {
        if (File.Exists(path) || Directory.Exists(path))
        {
            // Explorer takes the quoted path after the switch; Windows paths cannot contain quotes.
            Start("explorer.exe", $"/select,\"{path}\"");
            return;
        }

        var folder = Path.GetDirectoryName(path);
        while (folder is not null && !Directory.Exists(folder))
        {
            folder = Path.GetDirectoryName(folder);
        }

        if (folder is not null)
        {
            Start("explorer.exe", $"\"{folder}\"");
        }
    }

    public void OpenRecycleBin() => Start("explorer.exe", "shell:RecycleBinFolder");

    public void OpenWebPage(Uri page)
    {
        if (page.Scheme != Uri.UriSchemeHttps)
        {
            return;
        }

        try
        {
            using var _ = Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            logger.LogWarning(ex, "Could not open {Page}", page);
        }
    }

    public void OpenFolder(string folder)
    {
        if (Directory.Exists(folder))
        {
            Start("explorer.exe", $"\"{folder}\"");
        }
    }

    public void CopyToClipboard(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch (System.Runtime.InteropServices.ExternalException ex)
        {
            // Another program may hold the clipboard open for a moment.
            logger.LogWarning(ex, "Clipboard is busy");
        }
    }

    private void Start(string file, string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            logger.LogWarning(ex, "Could not start {File} {Arguments}", file, arguments);
        }
    }
}
