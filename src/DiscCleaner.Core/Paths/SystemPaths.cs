using System.Runtime.InteropServices;
using DiscCleaner.Core.Config;
using DiscCleaner.Core.Interop;

namespace DiscCleaner.Core.Paths;

/// <summary>
/// Well-known locations of the running system and user, resolved at runtime so nothing
/// machine-specific is ever hard-coded. Any entry may be <c>null</c> when it cannot be
/// determined. Tests can build an instance that points into a mock directory tree.
/// </summary>
public sealed record SystemPaths
{
    private static readonly Guid DownloadsFolderId = new("374DE290-123F-4565-9164-39C4925E467B");
    private static readonly Guid SavedGamesFolderId = new("4C5C32FF-BB9D-43B0-B5B4-2D72E54EAAA4");
    private static readonly Guid LocalLowFolderId = new("A520A1A4-1780-4FF6-BD18-167343C5AF16");

    public string? WindowsDirectory { get; init; }
    public string? ProgramFiles { get; init; }
    public string? ProgramFilesX86 { get; init; }
    public string? ProgramData { get; init; }

    /// <summary>Parent of all user profiles, e.g. <c>C:\Users</c>.</summary>
    public string? UsersRoot { get; init; }
    public string? UserProfile { get; init; }
    public string? PublicProfile { get; init; }
    public string? LocalAppData { get; init; }
    public string? RoamingAppData { get; init; }
    public string? LocalLowAppData { get; init; }
    public string? Temp { get; init; }

    public string? Desktop { get; init; }
    public string? Documents { get; init; }
    public string? Pictures { get; init; }
    public string? Videos { get; init; }
    public string? Music { get; init; }
    public string? Downloads { get; init; }
    public string? SavedGames { get; init; }
    public string? OneDrive { get; init; }

    /// <summary>Disc Cleaner's own data folder (settings, history, logs).</summary>
    public string? AppDataDirectory { get; init; }

    /// <summary>The running Disc Cleaner executable.</summary>
    public string? AppExecutable { get; init; }

    /// <summary>Detects every location on the current machine for the current user.</summary>
    public static SystemPaths Detect(AppPaths appPaths)
    {
        ArgumentNullException.ThrowIfNull(appPaths);

        var userProfile = Special(Environment.SpecialFolder.UserProfile);

        return new SystemPaths
        {
            WindowsDirectory = Special(Environment.SpecialFolder.Windows),
            ProgramFiles = Special(Environment.SpecialFolder.ProgramFiles) ?? Clean(Environment.GetEnvironmentVariable("ProgramW6432")),
            ProgramFilesX86 = Special(Environment.SpecialFolder.ProgramFilesX86),
            ProgramData = Special(Environment.SpecialFolder.CommonApplicationData),
            UsersRoot = userProfile is null ? null : Clean(Path.GetDirectoryName(userProfile)),
            UserProfile = userProfile,
            PublicProfile = Clean(Environment.GetEnvironmentVariable("PUBLIC")),
            LocalAppData = Special(Environment.SpecialFolder.LocalApplicationData),
            RoamingAppData = Special(Environment.SpecialFolder.ApplicationData),
            LocalLowAppData = Clean(GetKnownFolder(LocalLowFolderId)),
            Temp = Clean(Path.GetTempPath()),
            Desktop = Special(Environment.SpecialFolder.DesktopDirectory),
            Documents = Special(Environment.SpecialFolder.MyDocuments),
            Pictures = Special(Environment.SpecialFolder.MyPictures),
            Videos = Special(Environment.SpecialFolder.MyVideos),
            Music = Special(Environment.SpecialFolder.MyMusic),
            Downloads = Clean(GetKnownFolder(DownloadsFolderId)),
            SavedGames = Clean(GetKnownFolder(SavedGamesFolderId)),
            OneDrive = Clean(Environment.GetEnvironmentVariable("OneDrive")),
            AppDataDirectory = Clean(appPaths.RootDirectory),
            AppExecutable = Clean(Environment.ProcessPath),
        };
    }

    private static string? Special(Environment.SpecialFolder folder) =>
        Clean(Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify));

    /// <summary>Canonical long-name form, or <c>null</c> when unusable.</summary>
    private static string? Clean(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !PathNormalizer.TryNormalize(path, out var normalized, out _))
        {
            return null;
        }

        try
        {
            // e.g. %TEMP% is often reported with 8.3 short names.
            return PathResolver.ExpandShortNames(normalized);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return normalized;
        }
    }

    private static string? GetKnownFolder(Guid folderId)
    {
        var buffer = IntPtr.Zero;
        try
        {
            var hr = NativeMethods.SHGetKnownFolderPath(in folderId, 0, IntPtr.Zero, out buffer);
            return hr == 0 ? Marshal.PtrToStringUni(buffer) : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(buffer);
            }
        }
    }
}
