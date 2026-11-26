using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.IO.Enumeration;
using NsfCleaner.Core.Paths;
using static NsfCleaner.Core.Paths.PathComparison;

namespace NsfCleaner.Core.Protection;

/// <summary>
/// Level 4 protection: decides whether a path may ever be deleted.
/// </summary>
/// <remarks>
/// <para>
/// The rules are hard-coded (not user-configurable) but every location is taken from
/// <see cref="SystemPaths"/> or discovered per volume, so they adapt to any machine and
/// any drive layout — including a second Windows installation on another disk.
/// </para>
/// <para>
/// Two entry points:
/// <see cref="Evaluate"/> is fast and purely lexical (for labelling scanned items);
/// <see cref="EvaluateForDeletion"/> also expands 8.3 names, follows junctions and symbolic
/// links and inspects folder contents. It fails closed: whatever cannot be verified is protected.
/// </para>
/// </remarks>
public sealed class ProtectionGuard
{
    /// <summary>Items directly under a volume root that are never touched (any name starting with '$' too).</summary>
    private static readonly FrozenSet<string> VolumeSystemEntries = new[]
    {
        "System Volume Information", "pagefile.sys", "hiberfil.sys", "swapfile.sys",
        "bootmgr", "BOOTNXT", "Boot", "EFI", "Recovery", "Config.Msi",
        "Documents and Settings", "Windows.old",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The only folders inside a Windows directory whose contents may be cleaned.</summary>
    private static readonly string[] WindowsFolderCarveOuts =
    [
        "Temp",
        "Prefetch",
        @"SoftwareDistribution\Download",
        @"SoftwareDistribution\DeliveryOptimization",
        @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache",
        "Minidump",
        "LiveKernelReports",
    ];

    private static readonly string[] WindowsFileCarveOuts = ["MEMORY.DMP"];

    /// <summary>Windows Error Reporting queues are the only cleanable part of ProgramData\Microsoft.</summary>
    private static readonly string[] ProgramDataMicrosoftCarveOuts =
    [
        @"Windows\WER\ReportArchive",
        @"Windows\WER\ReportQueue",
        @"Windows\WER\Temp",
    ];

    /// <summary>Windows components installed under Program Files (plus any folder named Windows*).</summary>
    private static readonly FrozenSet<string> ProgramFilesSystemFolders = new[]
    {
        "WindowsApps", "ModifiableWindowsApps", "Common Files", "Internet Explorer",
        "Microsoft Update Health Tools", "dotnet", "Reference Assemblies", "MSBuild",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Under Program Files only folders with these names (and their contents) are cleanable.</summary>
    internal static readonly FrozenSet<string> CacheLikeFolderNames = new[]
    {
        "cache", "caches", "httpcache", "webcache", "shadercache", "shadercaches", "gpucache", "code cache",
        "logs", "log", "temp", "tmp", "dumps", "crashdumps", "crashes",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Executables, libraries, drivers, installers and scripts.</summary>
    internal static readonly FrozenSet<string> ExecutableExtensions = new[]
    {
        ".exe", ".dll", ".sys", ".drv", ".ocx", ".cpl", ".scr", ".com", ".efi", ".mui", ".winmd", ".node",
        ".msi", ".msp", ".msu", ".cat", ".jar", ".bat", ".cmd", ".ps1", ".vbs",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Folders under the users root that are templates or aliases, not anyone's data.</summary>
    private static readonly FrozenSet<string> SystemProfiles =
        new[] { "Default", "Default User", "All Users" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> AppDataSubfolders =
        new[] { "Local", "LocalLow", "Roaming" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private readonly string? _windowsDirectory;
    private readonly string? _programData;
    private readonly string? _programDataMicrosoft;
    private readonly string? _packageCache;
    private readonly string? _usersRoot;
    private readonly string? _appDataDirectory;
    private readonly string? _appExecutable;
    private readonly string[] _programFilesRoots;
    private readonly string[] _anchors;
    private readonly ConcurrentDictionary<string, VolumeInfo> _volumes = new(StringComparer.OrdinalIgnoreCase);

    public ProtectionGuard(SystemPaths systemPaths)
    {
        ArgumentNullException.ThrowIfNull(systemPaths);

        _windowsDirectory = Canonical(systemPaths.WindowsDirectory);
        _programData = Canonical(systemPaths.ProgramData);
        _programDataMicrosoft = _programData is null ? null : Path.Join(_programData, "Microsoft");
        _packageCache = _programData is null ? null : Path.Join(_programData, "Package Cache");
        _usersRoot = Canonical(systemPaths.UsersRoot);
        _appDataDirectory = Canonical(systemPaths.AppDataDirectory);
        _appExecutable = Canonical(systemPaths.AppExecutable);
        _programFilesRoots = Distinct(Canonical(systemPaths.ProgramFiles), Canonical(systemPaths.ProgramFilesX86));

        // Folders that may never be deleted themselves — nor any folder that contains them.
        _anchors = Distinct(
            _usersRoot,
            Canonical(systemPaths.UserProfile),
            Canonical(systemPaths.PublicProfile),
            Canonical(systemPaths.LocalAppData),
            Canonical(systemPaths.RoamingAppData),
            Canonical(systemPaths.LocalLowAppData),
            Canonical(systemPaths.Temp),
            Canonical(systemPaths.Desktop),
            Canonical(systemPaths.Documents),
            Canonical(systemPaths.Pictures),
            Canonical(systemPaths.Videos),
            Canonical(systemPaths.Music),
            Canonical(systemPaths.Downloads),
            Canonical(systemPaths.SavedGames),
            Canonical(systemPaths.OneDrive),
            _programData,
            _windowsDirectory,
            _appDataDirectory,
            _programFilesRoots.ElementAtOrDefault(0),
            _programFilesRoots.ElementAtOrDefault(1));
    }

    /// <summary>
    /// Fast, lexical check (no file-system access apart from cached per-volume probes).
    /// Suitable for labelling scanned entries; not sufficient on its own before deleting.
    /// </summary>
    public ProtectionVerdict Evaluate(string path) =>
        PathNormalizer.TryNormalize(path, out var normalized, out _)
            ? EvaluateCanonical(normalized)
            : new ProtectionVerdict(ProtectionReason.InvalidPath, null);

    /// <summary>
    /// Lexical check for the items inside a folder whose contents are cleaned while the folder
    /// itself stays (Temp, caches, Prefetch...). The folder may be protected itself — Temp is —
    /// while its contents are not. Each item is still checked before it is deleted.
    /// </summary>
    public ProtectionVerdict EvaluateContentsOf(string folder)
    {
        if (!PathNormalizer.TryNormalize(folder, out var normalized, out _))
        {
            return new ProtectionVerdict(ProtectionReason.InvalidPath, null);
        }

        if (Path.GetPathRoot(normalized)?.Length == normalized.Length)
        {
            return Deny(ProtectionReason.VolumeRoot, normalized);
        }

        // A neutral child name (no extension) stands for "any item in this folder".
        var verdict = EvaluateCanonical(Path.Join(normalized, "_"));
        return verdict with { CanonicalPath = normalized };
    }

    /// <summary>
    /// Thorough check to run immediately before deleting. Expands 8.3 names, follows
    /// junctions and symbolic links (on the path and, for folders, anywhere inside) and
    /// fails closed. A cleaner must delete <see cref="ProtectionVerdict.CanonicalPath"/>.
    /// </summary>
    public ProtectionVerdict EvaluateForDeletion(string path, CancellationToken cancellationToken = default)
    {
        if (!PathNormalizer.TryNormalize(path, out var normalized, out _))
        {
            return new ProtectionVerdict(ProtectionReason.InvalidPath, null);
        }

        string expanded;
        try
        {
            expanded = PathResolver.ExpandShortNames(normalized);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Deny(ProtectionReason.UnresolvablePath, normalized);
        }

        var lexical = EvaluateCanonical(expanded);
        if (lexical.IsProtected)
        {
            return lexical;
        }

        var resolved = PathResolver.Resolve(expanded);
        if (resolved.Status == ResolveStatus.Failed || resolved.FinalPath is null)
        {
            return Deny(ProtectionReason.UnresolvablePath, expanded);
        }

        if (!AreEqual(resolved.FinalPath, expanded) && EvaluateCanonical(resolved.FinalPath).IsProtected)
        {
            return new ProtectionVerdict(ProtectionReason.ProtectedLinkTarget, expanded, resolved.FinalPath);
        }

        // Deleting a link removes only the link, so its target's contents are irrelevant. Reparse
        // folders that are not links (OneDrive and other cloud folders) go with their contents.
        if (resolved.IsDirectory)
        {
            var isLink = resolved.IsReparsePoint ? PathResolver.IsLink(expanded, isDirectory: true) : false;
            if (isLink is null)
            {
                return Deny(ProtectionReason.UnresolvablePath, expanded);
            }

            var contents = isLink.Value ? ProtectionVerdict.Allowed(expanded) : EvaluateContents(expanded, cancellationToken);
            if (contents.IsProtected)
            {
                return contents;
            }
        }

        return ProtectionVerdict.Allowed(expanded);
    }

    private ProtectionVerdict EvaluateCanonical(string path)
    {
        if (PathNormalizer.IsUnc(path))
        {
            return Deny(ProtectionReason.NetworkPath, path);
        }

        var root = Path.GetPathRoot(path)!;
        var volume = _volumes.GetOrAdd(root, CreateVolumeInfo);
        if (volume.IsNetwork)
        {
            return Deny(ProtectionReason.NetworkPath, path);
        }

        if (path.Length <= root.Length)
        {
            return Deny(ProtectionReason.VolumeRoot, path);
        }

        var separator = path.IndexOf('\\', root.Length);
        var firstSegment = separator < 0 ? path[root.Length..] : path[root.Length..separator];
        if (firstSegment.StartsWith('$') || VolumeSystemEntries.Contains(firstSegment))
        {
            return Deny(ProtectionReason.VolumeSystemArea, path);
        }

        foreach (var windows in volume.WindowsInstallations)
        {
            if (IsSameOrUnder(path, windows.Directory))
            {
                var verdict = EvaluateInsideWindows(path, windows);
                if (verdict.IsProtected)
                {
                    return verdict;
                }
            }
        }

        // NSF Cleaner's own data and executable. (Folders that merely contain the data folder
        // are anchors below, so structural folders keep the more meaningful CriticalFolder reason.)
        if ((_appDataDirectory is not null && IsSameOrUnder(path, _appDataDirectory))
            || (_appExecutable is not null && AreEqual(path, _appExecutable)))
        {
            return Deny(ProtectionReason.ApplicationData, path);
        }

        if (_programData is not null && IsStrictlyUnder(path, _programData))
        {
            if (_packageCache is not null && IsSameOrUnder(path, _packageCache))
            {
                return Deny(ProtectionReason.InstallerCache, path);
            }

            if (_programDataMicrosoft is not null
                && IsSameOrUnder(path, _programDataMicrosoft)
                && !IsInsideCarveOut(path, _programDataMicrosoft, ProgramDataMicrosoftCarveOuts))
            {
                return Deny(ProtectionReason.SystemProgramData, path);
            }
        }

        foreach (var programFiles in volume.ProgramFilesDirectories)
        {
            if (IsSameOrUnder(path, programFiles))
            {
                var verdict = EvaluateInsideProgramFiles(path, programFiles);
                if (verdict.IsProtected)
                {
                    return verdict;
                }
            }
        }

        foreach (var anchor in _anchors)
        {
            if (IsSameOrUnder(anchor, path))
            {
                return Deny(ProtectionReason.CriticalFolder, path);
            }
        }

        if (_usersRoot is not null && IsStrictlyUnder(path, _usersRoot) && SystemProfiles.Contains(PathComparison.RelativeSegments(path, _usersRoot)[0]))
        {
            return Deny(ProtectionReason.SystemProfile, path);
        }

        if (_usersRoot is not null && IsStrictlyUnder(path, _usersRoot) && IsProfileStructureFolder(PathComparison.RelativeSegments(path, _usersRoot)))
        {
            return Deny(ProtectionReason.CriticalFolder, path);
        }

        // A folder that contains the running NSF Cleaner executable.
        if (_appExecutable is not null && IsStrictlyUnder(_appExecutable, path))
        {
            return Deny(ProtectionReason.ApplicationData, path);
        }

        return ProtectionVerdict.Allowed(path);
    }

    private static ProtectionVerdict EvaluateInsideWindows(string path, WindowsInstallation windows)
    {
        foreach (var file in windows.FileCarveOuts)
        {
            if (AreEqual(path, file))
            {
                return ProtectionVerdict.Allowed(path);
            }
        }

        foreach (var folder in windows.FolderCarveOuts)
        {
            if (AreEqual(path, folder))
            {
                return Deny(ProtectionReason.CriticalFolder, path);
            }

            if (IsStrictlyUnder(path, folder))
            {
                return ProtectionVerdict.Allowed(path);
            }
        }

        return Deny(ProtectionReason.WindowsDirectory, path);
    }

    private static ProtectionVerdict EvaluateInsideProgramFiles(string path, string programFiles)
    {
        var segments = PathComparison.RelativeSegments(path, programFiles);
        if (segments.Length == 0)
        {
            return Deny(ProtectionReason.CriticalFolder, path);
        }

        if (ProgramFilesSystemFolders.Contains(segments[0]) || segments[0].StartsWith("Windows", StringComparison.OrdinalIgnoreCase))
        {
            return Deny(ProtectionReason.SystemComponent, path);
        }

        if (segments.Length == 1)
        {
            return Deny(ProtectionReason.ProgramFilesApplication, path);
        }

        if (HasExecutableExtension(path))
        {
            return Deny(ProtectionReason.ProgramFilesExecutable, path);
        }

        var cacheIndex = Array.FindIndex(segments, 1, CacheLikeFolderNames.Contains);
        if (cacheIndex < 0)
        {
            return Deny(ProtectionReason.ProgramFilesApplication, path);
        }

        // The cache folder itself stays; only its contents are cleanable.
        return cacheIndex == segments.Length - 1
            ? Deny(ProtectionReason.CriticalFolder, path)
            : ProtectionVerdict.Allowed(path);
    }

    /// <summary>C:\Users\&lt;name&gt;, ...\AppData and ...\AppData\{Local,LocalLow,Roaming} of any profile.</summary>
    private static bool IsProfileStructureFolder(string[] segmentsBelowUsersRoot) => segmentsBelowUsersRoot switch
    {
        [_] => true,
        [_, var appData] => appData.Equals("AppData", StringComparison.OrdinalIgnoreCase),
        [_, var appData, var sub] => appData.Equals("AppData", StringComparison.OrdinalIgnoreCase) && AppDataSubfolders.Contains(sub),
        _ => false,
    };

    /// <summary>Walks a folder (never following links) and refuses it if anything inside is protected.</summary>
    private ProtectionVerdict EvaluateContents(string directory, CancellationToken cancellationToken)
    {
        var options = new EnumerationOptions
        {
            AttributesToSkip = 0,
            IgnoreInaccessible = false,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = false,
        };

        var pending = new Stack<string>();
        pending.Push(directory);

        while (pending.TryPop(out var current))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var entries = new FileSystemEnumerable<(string Path, FileAttributes Attributes)>(
                    current,
                    static (ref FileSystemEntry entry) => (entry.ToFullPath(), entry.Attributes),
                    options);

                foreach (var (entryPath, attributes) in entries)
                {
                    if (EvaluateCanonical(entryPath).IsProtected)
                    {
                        return new ProtectionVerdict(ProtectionReason.ContainsProtectedItem, directory, entryPath);
                    }

                    var isDirectory = attributes.HasFlag(FileAttributes.Directory);
                    if (attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        var isLink = PathResolver.IsLink(entryPath, isDirectory);
                        if (isLink is null)
                        {
                            return new ProtectionVerdict(ProtectionReason.UnresolvablePath, directory, entryPath);
                        }

                        if (isLink.Value)
                        {
                            var target = PathResolver.Resolve(entryPath);
                            if (target.Status == ResolveStatus.Failed || target.FinalPath is null)
                            {
                                return new ProtectionVerdict(ProtectionReason.UnresolvablePath, directory, entryPath);
                            }

                            if (EvaluateCanonical(target.FinalPath).IsProtected)
                            {
                                return new ProtectionVerdict(ProtectionReason.ContainsProtectedItem, directory, entryPath);
                            }

                            continue; // never descend into a link
                        }

                        // Not a link (cloud folder or placeholder): inspected like any other entry.
                    }

                    if (isDirectory)
                    {
                        pending.Push(entryPath);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Contents we cannot inspect are contents we cannot vouch for.
                return new ProtectionVerdict(ProtectionReason.UnresolvablePath, directory, current);
            }
        }

        return ProtectionVerdict.Allowed(directory);
    }

    private VolumeInfo CreateVolumeInfo(string root)
    {
        var isNetwork = false;
        try
        {
            isNetwork = new DriveInfo(root).DriveType == DriveType.Network;
        }
        catch (ArgumentException)
        {
            // Not a drive letter root; UNC paths are rejected before this point.
        }

        var windowsDirectories = new List<string>();
        if (_windowsDirectory is not null && AreEqual(Path.GetPathRoot(_windowsDirectory)!, root))
        {
            windowsDirectories.Add(_windowsDirectory);
        }

        // Any other Windows installation on this volume (dual boot, old system disk...).
        var conventionalWindows = Path.Join(root, "Windows");
        if (!isNetwork
            && !windowsDirectories.Contains(conventionalWindows, PathComparison.Comparer)
            && Directory.Exists(Path.Join(conventionalWindows, "System32")))
        {
            windowsDirectories.Add(conventionalWindows);
        }

        var programFiles = _programFilesRoots
            .Where(p => AreEqual(Path.GetPathRoot(p)!, root))
            .Append(Path.Join(root, "Program Files"))
            .Append(Path.Join(root, "Program Files (x86)"))
            .Distinct(PathComparison.Comparer)
            .ToArray();

        var installations = windowsDirectories
            .Select(w => new WindowsInstallation(
                w,
                WindowsFolderCarveOuts.Select(c => Path.Join(w, c)).ToArray(),
                WindowsFileCarveOuts.Select(c => Path.Join(w, c)).ToArray()))
            .ToArray();

        return new VolumeInfo(isNetwork, installations, programFiles);
    }

    private static bool IsInsideCarveOut(string path, string basePath, string[] carveOuts)
    {
        foreach (var carveOut in carveOuts)
        {
            if (IsStrictlyUnder(path, Path.Join(basePath, carveOut)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasExecutableExtension(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Length > 0 && ExecutableExtensions.Contains(extension);
    }

    private static ProtectionVerdict Deny(ProtectionReason reason, string path) => new(reason, path);

    private static string? Canonical(string? path)
    {
        if (path is null || !PathNormalizer.TryNormalize(path, out var normalized, out _))
        {
            return null;
        }

        try
        {
            return PathResolver.ExpandShortNames(normalized);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return normalized;
        }
    }

    private static string[] Distinct(params string?[] paths) =>
        paths.OfType<string>().Distinct(PathComparison.Comparer).ToArray();

    private sealed record WindowsInstallation(string Directory, string[] FolderCarveOuts, string[] FileCarveOuts);

    private sealed record VolumeInfo(bool IsNetwork, WindowsInstallation[] WindowsInstallations, string[] ProgramFilesDirectories);
}
