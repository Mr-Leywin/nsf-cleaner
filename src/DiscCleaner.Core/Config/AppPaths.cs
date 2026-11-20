namespace DiscCleaner.Core.Config;

/// <summary>
/// Where Disc Cleaner keeps its own data (settings, exclusions, history, logs).
/// The default root is resolved at runtime from the current user's local
/// application data folder, so no machine-specific path is ever hard-coded.
/// </summary>
public sealed class AppPaths
{
    public const string AppFolderName = "DiscCleaner";

    public AppPaths(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        if (!Path.IsPathFullyQualified(rootDirectory))
        {
            throw new ArgumentException("The data root must be an absolute path.", nameof(rootDirectory));
        }

        RootDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
    }

    /// <summary>Data root, e.g. <c>%LOCALAPPDATA%\DiscCleaner</c>.</summary>
    public string RootDirectory { get; }

    /// <summary>User settings and the exclusion list.</summary>
    public string SettingsFile => Path.Combine(RootDirectory, "settings.json");

    /// <summary>One audit log file per cleanup session.</summary>
    public string HistoryDirectory => Path.Combine(RootDirectory, "history");

    /// <summary>Diagnostic logs (skipped files, access errors, crashes).</summary>
    public string LogDirectory => Path.Combine(RootDirectory, "logs");

    /// <summary>
    /// Creates the default instance under <c>%LOCALAPPDATA%</c>. Local (not roaming)
    /// is deliberate: exclusions reference this machine's drives and folders.
    /// </summary>
    public static AppPaths CreateDefault()
    {
        var localAppData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);

        if (string.IsNullOrWhiteSpace(localAppData))
        {
            // Extremely rare (e.g. some service accounts); fall back to the temp folder.
            localAppData = Path.GetTempPath();
        }

        return new AppPaths(Path.Combine(localAppData, AppFolderName));
    }

    /// <summary>Creates every data directory that does not exist yet.</summary>
    public void EnsureCreated()
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(HistoryDirectory);
        Directory.CreateDirectory(LogDirectory);
    }
}
