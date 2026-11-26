using Microsoft.Win32;
using NsfCleaner.Core.Paths;

namespace NsfCleaner.Core.Cleanup;

/// <summary>Names of installed programs and their vendors, used to spot leftover AppData folders.</summary>
public interface IInstalledSoftwareCatalog
{
    /// <summary>Display names, publishers and install-folder names of installed software.</summary>
    IReadOnlyCollection<string> GetNames();
}

/// <summary>
/// Reads the "Apps &amp; features" uninstall entries (machine and user, 64- and 32-bit) and
/// the folder names under Program Files and <c>%LOCALAPPDATA%\Programs</c>. Read-only.
/// </summary>
public sealed class InstalledSoftwareCatalog(SystemPaths paths) : IInstalledSoftwareCatalog
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    public IReadOnlyCollection<string> GetNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (hive, view) in new[]
                 {
                     (RegistryHive.LocalMachine, RegistryView.Registry64),
                     (RegistryHive.LocalMachine, RegistryView.Registry32),
                     (RegistryHive.CurrentUser, RegistryView.Default),
                 })
        {
            ReadUninstallEntries(hive, view, names);
        }

        foreach (var root in new[] { paths.ProgramFiles, paths.ProgramFilesX86, Join(paths.LocalAppData, "Programs") })
        {
            AddFolderNames(root, depth: 2, names);
        }

        return names;
    }

    private static void ReadUninstallEntries(RegistryHive hive, RegistryView view, HashSet<string> names)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var uninstall = baseKey.OpenSubKey(UninstallKey);
            if (uninstall is null)
            {
                return;
            }

            foreach (var subKeyName in uninstall.GetSubKeyNames())
            {
                using var entry = uninstall.OpenSubKey(subKeyName);
                if (entry is null)
                {
                    continue;
                }

                Add(names, entry.GetValue("DisplayName") as string);
                Add(names, entry.GetValue("Publisher") as string);
                if (entry.GetValue("InstallLocation") is string location && location.Length > 3)
                {
                    Add(names, Path.GetFileName(location.TrimEnd('\\', '"', ' ').Trim('"')));
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // An unreadable hive only makes orphan detection more cautious, never less.
        }
    }

    private static void AddFolderNames(string? root, int depth, HashSet<string> names)
    {
        if (root is null || depth == 0)
        {
            return;
        }

        try
        {
            foreach (var folder in Directory.EnumerateDirectories(root))
            {
                Add(names, Path.GetFileName(folder));
                AddFolderNames(folder, depth - 1, names);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void Add(HashSet<string> names, string? name)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            names.Add(name.Trim());
        }
    }

    private static string? Join(string? root, string relative) => root is null ? null : Path.Join(root, relative);
}

/// <summary>Fuzzy "does this folder belong to installed software?" matching, erring towards yes.</summary>
internal sealed class SoftwareOwnership
{
    private readonly string[] _names;

    public SoftwareOwnership(IEnumerable<string> installedNames)
    {
        _names = installedNames.Select(Normalize).Where(n => n.Length >= 3).Distinct().ToArray();
    }

    /// <summary>
    /// A folder is owned when its normalised name equals, contains or is contained in an
    /// installed program or vendor name ("Mozilla" ~ "Mozilla Firefox", "obs-studio" ~ "OBS Studio").
    /// Names too short to compare are treated as owned.
    /// </summary>
    public bool IsOwned(string folderName)
    {
        var name = Normalize(folderName);
        if (name.Length < 3)
        {
            return true;
        }

        foreach (var installed in _names)
        {
            if (installed.Contains(name, StringComparison.Ordinal) || (installed.Length >= 4 && name.Contains(installed, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    internal static string Normalize(string name)
    {
        Span<char> buffer = stackalloc char[Math.Min(name.Length, 256)];
        var length = 0;
        foreach (var c in name.AsSpan(0, Math.Min(name.Length, 256)))
        {
            if (char.IsLetterOrDigit(c))
            {
                buffer[length++] = char.ToLowerInvariant(c);
            }
        }

        return new string(buffer[..length]);
    }
}
