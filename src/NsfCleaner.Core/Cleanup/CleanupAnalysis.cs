using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using NsfCleaner.Core.Config;
using NsfCleaner.Core.Exclusions;
using NsfCleaner.Core.Models;
using NsfCleaner.Core.Paths;
using NsfCleaner.Core.Protection;
using NsfCleaner.Core.Scanning;
using static NsfCleaner.Core.Paths.PathComparison;

namespace NsfCleaner.Core.Cleanup;

/// <summary>
/// Classifies one scan. Pass it to the scanner as the <see cref="IScanObserver"/>: files are
/// classified as they stream in (nothing is kept per file except the few that become
/// candidates). After the scan, <see cref="CompleteAsync"/> adds what needs the whole tree
/// (build output, empty folders, leftovers of uninstalled apps), checks shortcuts, looks for
/// duplicates and applies Level 4 protection and the exclusion locks.
/// </summary>
public sealed class CleanupAnalysis : IScanObserver
{
    private const long Megabyte = 1024 * 1024;
    private static readonly TimeSpan EmptyFolderMinAge = TimeSpan.FromDays(7);
    private static readonly TimeSpan OrphanMinIdle = TimeSpan.FromDays(90);
    private const long OrphanMinSize = Megabyte;

    /// <summary>System and runtime folders under AppData/ProgramData that are never leftovers.</summary>
    private static readonly FrozenSet<string> NeverOrphaned = new[]
    {
        "Microsoft", "Packages", "Programs", "Temp", "CrashDumps", "D3DSCache", "NVIDIA", "NVIDIA Corporation",
        "AMD", "ATI", "Intel", "Comms", "ConnectedDevicesPlatform", "ElevatedDiagnostics", "PlaceholderTileLogoFolder",
        "Publishers", "VirtualStore", "History", "Application Data", "Temporary Internet Files", "IsolatedStorage",
        "assembly", "Package Cache", "USOShared", "USOPrivate", "ssh", "Desktop", "Documents", "Start Menu",
        "Templates", "Favorites", "SoftwareDistribution", "Windows App Certification Kit", "WindowsHolographicDevices",
        "npm", "npm-cache", "pnpm", "pnpm-cache", "Yarn", "pip", "NuGet", "nvm", "fnm", "go", "go-build", "Python",
        "pypa", "dotnet", ".dotnet", "Sun", "Oracle", "Java",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Folders whose subfolders are installed games or programs.</summary>
    private static readonly FrozenSet<string> GameLibraryFolders = new[]
    {
        "XboxGames", "Epic Games", "GOG Games", "GOG Galaxy", "Riot Games", "EA Games", "Ubisoft Game Launcher",
        "Program Files", "Program Files (x86)",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    [ThreadStatic] private static CleanupAnalysis? t_owner;
    [ThreadStatic] private static FolderNode? t_folder;
    [ThreadStatic] private static FolderContext? t_context;

    private readonly SystemPaths _paths;
    private readonly ProtectionGuard _guard;
    private readonly IInstalledSoftwareCatalog _software;
    private readonly IRecycleBinInfo _recycleBin;
    private readonly ILogger _logger;
    private readonly ScanSettings _settings;
    private readonly IReadOnlyList<ExclusionRule> _exclusions;
    private readonly DateTime _now;
    private readonly bool _offerRecycleBins;

    private readonly LocationRule[] _folderRules;
    private readonly Dictionary<string, LocationRule[]> _fileRulesByFolder;
    private readonly IReadOnlyCollection<string> _knownApplicationFolders;
    private readonly string[] _appDataRoots;
    private readonly string[] _systemRoots;
    private readonly string[] _shortcutTrees;
    private readonly string? _recentFolder;
    private readonly FileLockFilter _fileLocks;
    private readonly ContentFilter _logFilter;
    private readonly ContentFilter _dumpFilter;

    private readonly ConcurrentDictionary<string, Aggregate> _aggregates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<FolderNode, ProjectMarkers> _markers = new();
    private readonly ConcurrentDictionary<string, byte> _appRootsWithPrograms = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<FolderNode, int> _binaries = new();
    private readonly ConcurrentQueue<(CleanupCandidate Candidate, FolderNode Folder)> _fileCandidates = new();
    private readonly ConcurrentQueue<(DuplicateInput Input, FolderNode Folder)> _duplicateInputs = new();
    private readonly ConcurrentQueue<(string Path, long Size, DateTime LastWrite)> _shortcuts = new();

    internal CleanupAnalysis(
        SystemPaths paths,
        ProtectionGuard guard,
        IInstalledSoftwareCatalog software,
        IRecycleBinInfo recycleBin,
        AppSettings settings,
        DateTime nowUtc,
        bool offerRecycleBins,
        ILogger logger)
    {
        _paths = paths;
        _guard = guard;
        _software = software;
        _recycleBin = recycleBin;
        _logger = logger;
        _settings = settings.Scan;
        _now = nowUtc;
        _offerRecycleBins = offerRecycleBins;
        _exclusions = settings.Exclusions.ComposeWith(BuiltInExclusions.Create(paths));

        var rules = CleanupCatalog.Create(paths);
        _folderRules = rules.Where(r => r.File is null).ToArray();
        _fileRulesByFolder = rules
            .Where(r => r.File is not null)
            .GroupBy(r => Path.GetDirectoryName(r.File!)!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
        _knownApplicationFolders = CleanupCatalog.KnownApplicationFolders(rules, paths);

        _appDataRoots = new[] { paths.LocalAppData, paths.RoamingAppData, paths.LocalLowAppData, paths.ProgramData }.OfType<string>().ToArray();
        _systemRoots = new[] { paths.WindowsDirectory, paths.ProgramFiles, paths.ProgramFilesX86 }.OfType<string>().ToArray();
        _shortcutTrees = new[]
        {
            paths.Desktop,
            Join(paths.RoamingAppData, @"Microsoft\Windows\Start Menu"),
            Join(paths.RoamingAppData, @"Microsoft\Internet Explorer\Quick Launch"),
        }.OfType<string>().ToArray();
        _recentFolder = Join(paths.RoamingAppData, @"Microsoft\Windows\Recent");
        _fileLocks = new FileLockFilter(_exclusions);
        _logFilter = new ContentFilter { Extensions = [.. FileTypes.LogExtensions], MinAge = TimeSpan.FromDays(_settings.OldLogAgeDays) };
        _dumpFilter = new ContentFilter { Extensions = [.. FileTypes.DumpExtensions] };
    }

    /// <summary>Exclusion rules in effect (built-ins with overrides, then user rules): use the same for the scan request.</summary>
    public IReadOnlyList<ExclusionRule> Exclusions => _exclusions;

    // ===================================================================== streaming

    public void OnFile(in ScannedFile file)
    {
        var context = GetContext(file.Folder, file.DirectoryPath);
        var name = file.Name;

        var marker = FileTypes.MarkerOf(name);
        if (marker != ProjectMarkers.None)
        {
            _markers.AddOrUpdate(file.Folder, marker, (_, existing) => existing | marker);
        }

        var binary = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? ApplicationTrees.Executable
            : name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? ApplicationTrees.Library
            : 0;
        if (binary != 0)
        {
            _binaries.AddOrUpdate(file.Folder, binary, (_, existing) => existing | binary);
            if (context.AppRoot is not null && binary == ApplicationTrees.Executable)
            {
                _appRootsWithPrograms.TryAdd(context.AppRoot, 0);
            }
        }

        foreach (var rule in context.FileRules)
        {
            if (AreEqual(rule.File!, Path.Join(file.DirectoryPath, name)))
            {
                AddToAggregate(rule.Id, rule, rule.File!, CandidateKind.File, rule.Title, null, file);
                return;
            }
        }

        // Known locations claim everything inside them.
        if (context.Rule is { } location)
        {
            var filter = location.Filter;
            var matches = filter is null
                || ((filter.Recursive || context.IsRuleFolderItself) && filter.Matches(name, file.LastWriteTimeUtc, _now));
            if (matches && !_fileLocks.IsLocked(file.DirectoryPath, name))
            {
                AddToAggregate(location.Id, location, context.RuleFolder!, CandidateKind.FolderContents, location.Title, filter, file);
            }

            return;
        }

        if (context.InShortcutFolder && name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            _shortcuts.Enqueue((Path.Join(file.DirectoryPath, name), file.SizeOnDisk, file.LastWriteTimeUtc));
            return;
        }

        // Application data: old logs and crash dumps, grouped per application folder.
        if (context.AppRoot is not null)
        {
            if (FileTypes.HasExtension(name, FileTypes.LogExtensions)
                && _now - file.LastWriteTimeUtc >= _logFilter.MinAge
                && !_fileLocks.IsLocked(file.DirectoryPath, name))
            {
                AddToAggregate("logs", null, context.AppRoot, CandidateKind.FolderContents, $"Eski günlük dosyaları: {Path.GetFileName(context.AppRoot)}", _logFilter, file, CleanupCategory.OldLogs);
            }
            else if (FileTypes.HasExtension(name, FileTypes.DumpExtensions) && !_fileLocks.IsLocked(file.DirectoryPath, name))
            {
                AddToAggregate("dumps", null, context.AppRoot, CandidateKind.FolderContents, $"Çökme dökümleri: {Path.GetFileName(context.AppRoot)}", _dumpFilter, file, CleanupCategory.CrashDumps);
            }

            return;
        }

        if (!context.InUserArea || file.IsCloudPlaceholder || file.IsReparsePoint)
        {
            return;
        }

        ClassifyUserFile(file, context);
    }

    private void ClassifyUserFile(in ScannedFile file, FolderContext context)
    {
        var size = file.SizeOnDisk;
        var arrived = Max(file.CreationTimeUtc, file.LastWriteTimeUtc);
        var lastUsed = Max(arrived, file.LastAccessTimeUtc);

        (CleanupCategory Category, string Title)? hit = null;
        if (context.InDownloads
            && FileTypes.HasExtension(file.Name, FileTypes.InstallerAndArchiveExtensions)
            && _now - arrived >= TimeSpan.FromDays(_settings.OldDownloadAgeDays))
        {
            hit = (CleanupCategory.OldDownloads, $"Eski indirme ({(int)(_now - arrived).TotalDays} gün)");
        }
        else if (size >= _settings.LargeFileThresholdMb * Megabyte)
        {
            hit = (CleanupCategory.LargeFiles, "Büyük dosya");
        }
        else if (size >= _settings.StaleFileMinSizeMb * Megabyte && _now - lastUsed >= TimeSpan.FromDays(_settings.StaleFileAgeDays))
        {
            hit = (CleanupCategory.StaleFiles, $"Uzun süredir kullanılmıyor ({(int)(_now - lastUsed).TotalDays} gün)");
        }

        if (hit is { } found)
        {
            _fileCandidates.Enqueue((new CleanupCandidate
            {
                Path = file.FullPath,
                Kind = CandidateKind.File,
                Category = found.Category,
                Level = RiskLevel.Review,
                RuleId = found.Category.ToString(),
                Title = found.Title,
                Size = size,
                FileCount = 1,
                LastWriteTimeUtc = file.LastWriteTimeUtc,
                LastAccessTimeUtc = file.LastAccessTimeUtc,
            }, file.Folder));
        }

        if (_settings.FindDuplicates
            && file.Length >= _settings.DuplicateMinSizeKb * 1024L
            && !FileTypes.HasExtension(file.Name, ProtectionGuard.ExecutableExtensions))
        {
            _duplicateInputs.Enqueue((new DuplicateInput(file.FullPath, file.Length, file.CreationTimeUtc, file.LastWriteTimeUtc), file.Folder));
        }
    }

    private void AddToAggregate(
        string ruleId,
        LocationRule? rule,
        string path,
        CandidateKind kind,
        string title,
        ContentFilter? filter,
        in ScannedFile file,
        CleanupCategory? category = null)
    {
        var aggregate = _aggregates.GetOrAdd(
            ruleId + "|" + path,
            _ => new Aggregate(ruleId, category ?? rule!.Category, rule?.Level ?? RiskLevel.Safe, title, path, kind, filter));
        aggregate.Add(file.SizeOnDisk, file.LastWriteTimeUtc);
    }

    private FolderContext GetContext(FolderNode folder, string path)
    {
        // A folder's files arrive together from one worker: remembering the last folder per thread suffices.
        if (ReferenceEquals(t_owner, this) && ReferenceEquals(t_folder, folder))
        {
            return t_context!;
        }

        var context = CreateContext(path);
        t_owner = this;
        t_folder = folder;
        t_context = context;
        return context;
    }

    private FolderContext CreateContext(string path)
    {
        var context = new FolderContext
        {
            FileRules = _fileRulesByFolder.GetValueOrDefault(path) ?? [],
            InDownloads = _paths.Downloads is not null && IsSameOrUnder(path, _paths.Downloads),
            InShortcutFolder = _shortcutTrees.Any(t => IsSameOrUnder(path, t)) || (_recentFolder is not null && AreEqual(path, _recentFolder)),
        };

        foreach (var rule in _folderRules)
        {
            if (rule.TryMatch(path, out var folder))
            {
                context.Rule = rule;
                context.RuleFolder = folder;
                context.IsRuleFolderItself = folder.Length == path.Length;
                break;
            }
        }

        foreach (var root in _appDataRoots)
        {
            if (IsSameOrUnder(path, root))
            {
                context.AppRoot = AppRootOf(path, root);
                break;
            }
        }

        context.InUserArea = context.AppRoot is null
            && !IsApplicationContent(path)
            && !IsOtherProfile(path);
        return context;
    }

    /// <summary>The application folder a path belongs to: <c>Local\Discord</c>, <c>Local\Packages\Foo_123</c>...</summary>
    private static string AppRootOf(string path, string root)
    {
        var relative = RelativeSegments(path, root);
        if (relative.Length == 0)
        {
            return root;
        }

        var depth = relative[0].Equals("Packages", StringComparison.OrdinalIgnoreCase) && relative.Length > 1 ? 2 : 1;
        return Path.Join(root, string.Join('\\', relative, 0, depth));
    }

    /// <summary>Another user's profile, the Default template or Public: not this user's files.</summary>
    private bool IsOtherProfile(string path) =>
        _paths.UsersRoot is not null
        && IsStrictlyUnder(path, _paths.UsersRoot)
        && (_paths.UserProfile is null || !IsSameOrUnder(path, _paths.UserProfile));

    private bool IsApplicationContent(string path)
    {
        foreach (var root in _systemRoots)
        {
            if (IsSameOrUnder(path, root))
            {
                return true;
            }
        }

        var segments = path.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 1; i < segments.Length; i++)
        {
            if (segments[i].StartsWith('.') || FileTypes.ApplicationContentFolders.Contains(segments[i]))
            {
                return true;
            }
        }

        return false;
    }

    // ===================================================================== completion

    /// <summary>Finishes the analysis after the scan has completed.</summary>
    public async Task<CleanupReport> CompleteAsync(ScanResult scan, IProgress<AnalysisProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scan);
        return await Task.Run(() => Complete(scan, progress, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private CleanupReport Complete(ScanResult scan, IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        progress?.Report(new AnalysisProgress(AnalysisStage.Classifying, 0, 1));

        var applications = new ApplicationTrees(_binaries, ContainerFolders(scan));
        var candidates = new List<CleanupCandidate>();
        candidates.AddRange(WithinScannedRoots(_aggregates.Values.Select(a => a.ToCandidate()), scan));
        if (_offerRecycleBins)
        {
            candidates.AddRange(RecycleBins(scan));
        }

        if (!scan.WasCancelled)
        {
            foreach (var root in scan.Roots.Where(r => r.Tree is not null && !r.Tree.HasFlag(FolderFlags.Excluded)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                WalkTree(root, candidates, applications);
            }

            if (_settings.FindOrphanedAppData)
            {
                candidates.AddRange(FindOrphans(scan));
            }
        }

        // Files of installed programs, and files that a folder candidate already covers, are not
        // offered on their own (nor read for duplicate detection).
        var covering = CoveringPaths(candidates);
        bool Offerable(string path, FolderNode folder) => !applications.IsInsideApplication(folder) && !IsCovered(path, covering);

        candidates.AddRange(_fileCandidates.Where(f => Offerable(f.Candidate.Path, f.Folder)).Select(f => f.Candidate));
        candidates.AddRange(BrokenShortcuts(progress, cancellationToken));
        var duplicateInputs = _duplicateInputs.Where(d => Offerable(d.Input.Path, d.Folder)).Select(d => d.Input).ToList();

        var finder = new DuplicateFinder(_logger);
        var groups = new List<DuplicateGroup>();
        var cancelled = false;
        try
        {
            groups = finder.Find(duplicateInputs, progress, cancellationToken);
            foreach (var group in groups)
            {
                candidates.AddRange(group.Files.Where(f => !f.IsSuggestedKeeper).Select(f => new CleanupCandidate
                {
                    Path = f.Path,
                    Kind = CandidateKind.File,
                    Category = CleanupCategory.Duplicates,
                    Level = RiskLevel.Review,
                    RuleId = "duplicates",
                    Title = $"Kopya dosya ({group.Files.Count} kopya)",
                    Size = group.Size,
                    FileCount = 1,
                    LastWriteTimeUtc = f.LastWriteTimeUtc,
                    DuplicateGroupId = group.Id,
                }));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            cancelled = true;
            groups = [];
        }

        var final = RemoveOverlaps(ApplyProtectionAndLocks(candidates))
            .OrderBy(c => c.Level)
            .ThenByDescending(c => c.Size)
            .ToList();

        progress?.Report(new AnalysisProgress(AnalysisStage.Finished, 1, 1));
        _logger.LogInformation(
            "Cleanup analysis: {Count} candidates, {Groups} duplicate groups in {Duration}",
            final.Count,
            groups.Count,
            clock.Elapsed);

        return new CleanupReport
        {
            Candidates = final,
            DuplicateGroups = groups,
            UnreadableFiles = finder.UnreadableFiles,
            WasCancelled = cancelled || scan.WasCancelled,
            Duration = clock.Elapsed,
        };
    }

    /// <summary>
    /// A location rule names a whole folder (e.g. <c>%TEMP%</c>), but a folder scan may have read
    /// only part of it. Cleaning acts on the candidate's path, so it must never reach beyond what
    /// was scanned: such a candidate is narrowed to the scanned root inside it (its contents; the
    /// root itself stays). With several scanned roots inside one rule folder the found sizes
    /// cannot be told apart, so that candidate is dropped.
    /// </summary>
    private IEnumerable<CleanupCandidate> WithinScannedRoots(IEnumerable<CleanupCandidate> found, ScanResult scan)
    {
        var roots = scan.Roots.Where(r => r.Tree is not null && r.Path is not null).Select(r => r.Path!).ToList();
        foreach (var candidate in found)
        {
            if (roots.Any(root => IsSameOrUnder(candidate.Path, root)))
            {
                yield return candidate;
                continue;
            }

            var inside = roots.Where(root => IsStrictlyUnder(root, candidate.Path)).ToList();
            if (inside.Count == 1)
            {
                yield return candidate with { Path = inside[0], Kind = CandidateKind.FolderContents };
            }
            else
            {
                _logger.LogDebug("Not offered (only partly scanned): {Path}", candidate.Path);
            }
        }
    }

    private IEnumerable<CleanupCandidate> RecycleBins(ScanResult scan)
    {
        foreach (var drive in scan.Roots.Select(r => r.Drive).OfType<Drives.DriveDescriptor>().DistinctBy(d => d.Root, StringComparer.OrdinalIgnoreCase))
        {
            if (_recycleBin.Query(drive.Root) is { Items: > 0 } bin)
            {
                yield return new CleanupCandidate
                {
                    Path = drive.Root,
                    Kind = CandidateKind.RecycleBin,
                    Category = CleanupCategory.RecycleBin,
                    Level = RiskLevel.Safe,
                    RuleId = "recycle-bin",
                    Title = $"Geri Dönüşüm Kutusu ({drive.Root.TrimEnd('\\')})",
                    Size = bin.Size,
                    FileCount = bin.Items,
                };
            }
        }
    }

    /// <summary>Build output of inactive projects and empty folders, in one top-down pass.</summary>
    private void WalkTree(ScanRootResult root, List<CleanupCandidate> candidates, ApplicationTrees applications)
    {
        var gitIgnore = new GitIgnoreEvaluator();
        var pending = new Stack<(FolderNode Node, string Path)>();
        pending.Push((root.Tree!, root.Path!));

        while (pending.TryPop(out var item))
        {
            var (node, path) = item;
            if (!IsUserTree(path) || applications.IsApplicationRoot(node))
            {
                continue; // program and system folders: their structure is not ours to tidy
            }

            var isVolumeRoot = Path.GetPathRoot(path)?.Length == path.Length;

            var markers = _markers.GetValueOrDefault(node);
            if (node.Children.Any(c => c.Name.Equals("Assets", StringComparison.OrdinalIgnoreCase))
                && node.Children.Any(c => c.Name.Equals("ProjectSettings", StringComparison.OrdinalIgnoreCase)))
            {
                markers |= ProjectMarkers.Unity;
            }

            foreach (var child in node.Children)
            {
                var childPath = Path.Join(path, child.Name);
                if (child.HasFlag(FolderFlags.Link) || child.HasFlag(FolderFlags.Excluded) || child.HasFlag(FolderFlags.NotScanned))
                {
                    continue;
                }

                if (FileTypes.IsBuildOutput(child.Name, markers))
                {
                    applications.AddGeneratedTree(child); // even when the project is active: its files are not the user's own
                    if (BuildOutputCandidate(root, node, child, childPath, markers, gitIgnore) is { } output)
                    {
                        candidates.Add(output);
                    }

                    continue; // never look inside build output
                }

                // The outermost old empty folder is listed; a recent or protected one (Documents...)
                // is looked into, as it may hold old empty folders of its own.
                if (child.TotalFileCount == 0 && isVolumeRoot)
                {
                    continue; // empty folders at a drive's root are usually made by Windows or setup programs (inetpub, PerfLogs...)
                }

                if (child.TotalFileCount == 0
                    && !child.HasFlag(FolderFlags.InGitRepository)
                    && IsCertainlyEmpty(child, out var lastChange)
                    && _now - lastChange >= EmptyFolderMinAge
                    && IsUserTree(childPath)
                    && !_guard.Evaluate(childPath).IsProtected)
                {
                    candidates.Add(new CleanupCandidate
                    {
                        Path = childPath,
                        Kind = CandidateKind.Folder,
                        Category = CleanupCategory.EmptyFolders,
                        Level = RiskLevel.Safe,
                        RuleId = "empty-folders",
                        Title = "Boş klasör",
                        LastWriteTimeUtc = lastChange,
                        SuggestByDefault = false,
                    });
                    continue;
                }

                pending.Push((child, childPath));
            }
        }
    }

    private CleanupCandidate? BuildOutputCandidate(ScanRootResult root, FolderNode project, FolderNode output, string outputPath, ProjectMarkers markers, GitIgnoreEvaluator gitIgnore)
    {
        if (output.TotalSize == 0)
        {
            return null;
        }

        // When was the project itself (not its build output) last changed?
        var activity = project.OwnLatestFileWriteUtc;
        foreach (var sibling in project.Children)
        {
            if (!FileTypes.IsBuildOutput(sibling.Name, markers | ProjectMarkers.Unity) && sibling.LatestFileWriteUtc > activity)
            {
                activity = sibling.LatestFileWriteUtc;
            }
        }

        var idle = _now - activity;
        if (idle < TimeSpan.FromDays(_settings.InactiveProjectAgeDays))
        {
            return null;
        }

        // Inside a Git working tree only folders Git ignores are build output; a tracked "build" folder is source.
        if (output.HasFlag(FolderFlags.InGitRepository))
        {
            var repository = output.GetGitRepositoryRoot()?.GetFullPath() ?? root.EnclosingGitRepository;
            if (repository is null || !gitIgnore.IsIgnoredDirectory(repository, outputPath))
            {
                return null;
            }
        }

        var days = activity == default ? (int?)null : (int)idle.TotalDays;
        return new CleanupCandidate
        {
            Path = outputPath,
            Kind = CandidateKind.Folder,
            Category = CleanupCategory.DevBuildOutput,
            Level = RiskLevel.Regenerable,
            RuleId = "dev." + output.Name.ToLowerInvariant(),
            Title = days is null
                ? $"{output.Name} — {project.Name} projesi"
                : $"{output.Name} — {project.Name} projesi ({days} gündür değişmedi)",
            Size = output.TotalSize,
            FileCount = output.TotalFileCount,
            LastWriteTimeUtc = activity == default ? null : activity,
        };
    }

    /// <summary>No files anywhere below, and nothing hidden from the scan (links, exclusions, errors).</summary>
    private static bool IsCertainlyEmpty(FolderNode folder, out DateTime lastChange)
    {
        const FolderFlags unknown = FolderFlags.Link | FolderFlags.Excluded | FolderFlags.Inaccessible | FolderFlags.Incomplete | FolderFlags.NotScanned;
        lastChange = default;
        foreach (var node in folder.EnumerateSubtree())
        {
            if ((node.Flags & unknown) != 0 || node.OwnFileCount != 0)
            {
                return false;
            }

            if (node.LastWriteTimeUtc > lastChange)
            {
                lastChange = node.LastWriteTimeUtc;
            }
        }

        return true;
    }

    /// <summary>Where build output and empty folders are looked for: user folders, not program or system data.</summary>
    private bool IsUserTree(string path)
    {
        foreach (var root in _appDataRoots)
        {
            if (IsSameOrUnder(path, root))
            {
                return false;
            }
        }

        return !IsApplicationContent(path) && !IsOtherProfile(path);
    }

    private IEnumerable<CleanupCandidate> FindOrphans(ScanResult scan)
    {
        SoftwareOwnership? ownership = null;
        foreach (var root in _appDataRoots)
        {
            var parent = scan.Roots
                .Select(r => r.Tree)
                .OfType<FolderNode>()
                .Select(t => t.Find(root))
                .FirstOrDefault(n => n is not null);
            if (parent is null)
            {
                continue;
            }

            foreach (var folder in parent.Children)
            {
                const FolderFlags unknown = FolderFlags.Link | FolderFlags.Excluded | FolderFlags.Inaccessible | FolderFlags.Incomplete | FolderFlags.NotScanned;
                var path = Path.Join(root, folder.Name);
                if ((folder.Flags & unknown) != 0
                    || folder.TotalSize < OrphanMinSize
                    || _now - folder.LatestFileWriteUtc < OrphanMinIdle
                    || NeverOrphaned.Contains(folder.Name)
                    || _knownApplicationFolders.Contains(folder.Name)
                    || folder.Name.StartsWith('.') || folder.Name.StartsWith('{') || folder.Name.StartsWith("regid.", StringComparison.OrdinalIgnoreCase)
                    || (_paths.Temp is not null && AreEqual(path, _paths.Temp))
                    || _appRootsWithPrograms.ContainsKey(path)
                    || HasIncompleteSubtree(folder))
                {
                    continue;
                }

                ownership ??= new SoftwareOwnership(_software.GetNames().Concat(InstalledNamesFromTree(scan)));
                if (ownership.IsOwned(folder.Name))
                {
                    continue;
                }

                yield return new CleanupCandidate
                {
                    Path = path,
                    Kind = CandidateKind.Folder,
                    Category = CleanupCategory.OrphanedAppData,
                    Level = RiskLevel.Review,
                    RuleId = "orphaned-app-data",
                    Title = $"Kaldırılmış bir uygulamadan kalmış olabilir: {folder.Name}",
                    Size = folder.TotalSize,
                    FileCount = folder.TotalFileCount,
                    LastWriteTimeUtc = folder.LatestFileWriteUtc,
                };
            }
        }
    }

    private static bool HasIncompleteSubtree(FolderNode folder) =>
        folder.EnumerateSubtree().Any(n => (n.Flags & (FolderFlags.Inaccessible | FolderFlags.Incomplete | FolderFlags.NotScanned)) != 0);

    private IEnumerable<CleanupCandidate> BrokenShortcuts(IProgress<AnalysisProgress>? progress, CancellationToken cancellationToken)
    {
        var shortcuts = _shortcuts.ToArray();
        var drives = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var results = new List<CleanupCandidate>();
        for (var i = 0; i < shortcuts.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (i % 64 == 0)
            {
                progress?.Report(new AnalysisProgress(AnalysisStage.CheckingShortcuts, i, shortcuts.Length));
            }

            var (path, size, lastWrite) = shortcuts[i];
            var target = ShortcutReader.TryReadLocalTarget(path);
            if (target is null || !IsOnReadyFixedDrive(target, drives) || File.Exists(target) || Directory.Exists(target))
            {
                continue;
            }

            results.Add(new CleanupCandidate
            {
                Path = path,
                Kind = CandidateKind.File,
                Category = CleanupCategory.BrokenShortcuts,
                Level = RiskLevel.Safe,
                RuleId = "broken-shortcuts",
                Title = $"Bozuk kısayol → {target}",
                Size = size,
                FileCount = 1,
                LastWriteTimeUtc = lastWrite,
            });
        }

        return results;
    }

    private static bool IsOnReadyFixedDrive(string target, Dictionary<string, bool> cache)
    {
        var root = Path.GetPathRoot(target);
        if (root is null || root.Length != 3)
        {
            return false;
        }

        if (!cache.TryGetValue(root, out var ready))
        {
            try
            {
                var drive = new DriveInfo(root);
                ready = drive.IsReady && drive.DriveType == DriveType.Fixed;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException)
            {
                ready = false;
            }

            cache[root] = ready;
        }

        return ready;
    }

    /// <summary>Level 4 never becomes a candidate (large files are listed for information); locks are attached.</summary>
    private List<CleanupCandidate> ApplyProtectionAndLocks(List<CleanupCandidate> candidates)
    {
        var locks = new CandidateLocks(_exclusions, _paths);
        var result = new List<CleanupCandidate>(candidates.Count);

        foreach (var candidate in candidates)
        {
            if (candidate.Kind == CandidateKind.RecycleBin)
            {
                result.Add(candidate);
                continue;
            }

            // Names ending in a dot or a space cannot be addressed safely: path normalisation would
            // turn them into a different path. They are never offered.
            if (!PathNormalizer.TryNormalize(candidate.Path, out var normalized, out _) || !AreEqual(normalized, candidate.Path))
            {
                _logger.LogDebug("Not offered (path cannot be addressed safely): {Path}", candidate.Path);
                continue;
            }

            var verdict = candidate.Kind == CandidateKind.FolderContents
                ? _guard.EvaluateContentsOf(candidate.Path)
                : _guard.Evaluate(candidate.Path);
            if (verdict.IsProtected)
            {
                if (candidate.Category == CleanupCategory.LargeFiles)
                {
                    result.Add(candidate with { Level = RiskLevel.Protected, Protection = verdict.Reason, Title = "Büyük sistem dosyası" });
                }

                continue;
            }

            var lockMatch = locks.Find(candidate);
            result.Add(lockMatch is null ? candidate : candidate with { Lock = lockMatch });
        }

        return result;
    }

    /// <summary>
    /// Game and program names seen in the scanned tree: Steam libraries, Xbox/Epic/GOG/Riot game
    /// folders and Program Files of every drive. Store games and portable installs are missing
    /// from the registry's uninstall list; their AppData folders are not leftovers.
    /// </summary>
    private static HashSet<string> InstalledNamesFromTree(ScanResult scan)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tree in scan.Roots.Select(r => r.Tree).OfType<FolderNode>())
        {
            foreach (var node in tree.EnumerateSubtree())
            {
                var isLibrary = (node.Name.Equals("common", StringComparison.OrdinalIgnoreCase)
                        && node.Parent?.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase) == true)
                    || GameLibraryFolders.Contains(node.Name);
                if (!isLibrary)
                {
                    continue;
                }

                foreach (var child in node.Children)
                {
                    names.Add(child.Name);
                    if (node.Name.StartsWith("Program Files", StringComparison.OrdinalIgnoreCase))
                    {
                        names.UnionWith(child.Children.Select(c => c.Name));
                    }
                }
            }
        }

        return names;
    }

    /// <summary>Folders that hold everything of a kind (drive roots, the profile, Desktop...): never "a program".</summary>
    private HashSet<FolderNode> ContainerFolders(ScanResult scan)
    {
        var paths = new[]
        {
            _paths.UsersRoot, _paths.UserProfile, _paths.Desktop, _paths.Documents, _paths.Downloads, _paths.Pictures,
            _paths.Videos, _paths.Music, _paths.OneDrive, _paths.SavedGames, _paths.LocalAppData, _paths.RoamingAppData,
            _paths.LocalLowAppData, _paths.ProgramData,
        }.OfType<string>().ToList();

        var containers = new HashSet<FolderNode>(ReferenceEqualityComparer.Instance);
        foreach (var tree in scan.Roots.Select(r => r.Tree).OfType<FolderNode>())
        {
            if (Path.GetPathRoot(tree.Name)?.Length == tree.Name.Length)
            {
                containers.Add(tree);
            }

            foreach (var path in paths)
            {
                if (tree.Find(path) is { } node)
                {
                    containers.Add(node);
                }
            }
        }

        return containers;
    }

    private static HashSet<string> CoveringPaths(IEnumerable<CleanupCandidate> candidates) =>
        candidates
            .Where(c => c.Kind == CandidateKind.Folder || (c.Kind == CandidateKind.FolderContents && c.Filter is null))
            .Select(c => c.Path)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static bool IsCovered(string path, HashSet<string> covering)
    {
        for (var parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
        {
            if (covering.Contains(parent))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A candidate that deletes a whole folder covers everything inside it, so nothing inside is
    /// listed twice. For the same file, the most specific reason wins (duplicate &gt; old download &gt;
    /// large &gt; unused).
    /// </summary>
    private static List<CleanupCandidate> RemoveOverlaps(List<CleanupCandidate> candidates)
    {
        static bool CoversContents(CleanupCandidate c) =>
            c.Kind == CandidateKind.Folder || (c.Kind == CandidateKind.FolderContents && c.Filter is null);

        var covering = candidates.Where(c => CoversContents(c) && !c.IsProtected).Select(c => c.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var byPath = new Dictionary<string, CleanupCandidate>(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in candidates)
        {
            if (candidate.Kind == CandidateKind.RecycleBin)
            {
                byPath["recycle:" + candidate.Path] = candidate;
                continue;
            }

            var coveredBySame = !CoversContents(candidate) && covering.Contains(candidate.Path);
            var coveredAbove = false;
            for (var parent = Path.GetDirectoryName(candidate.Path); parent is not null && !coveredAbove; parent = Path.GetDirectoryName(parent))
            {
                coveredAbove = covering.Contains(parent);
            }

            if (coveredBySame || coveredAbove)
            {
                continue;
            }

            // One entry per file; folder entries of different rules (old logs, dumps) may share a folder.
            var key = candidate.Kind == CandidateKind.File ? candidate.Path : $"{candidate.Path}|{candidate.RuleId}";
            if (!byPath.TryGetValue(key, out var existing) || Priority(candidate) > Priority(existing))
            {
                byPath[key] = candidate;
            }
        }

        return [.. byPath.Values];
    }

    private static int Priority(CleanupCandidate candidate) => candidate.Category switch
    {
        CleanupCategory.Duplicates => 4,
        CleanupCategory.OldDownloads => 3,
        CleanupCategory.LargeFiles => 2,
        CleanupCategory.StaleFiles => 1,
        _ => 0,
    };

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    private static string? Join(string? root, string relative) => root is null ? null : Path.Join(root, relative);

    /// <summary>
    /// Recognises programs installed outside Program Files (games on another drive, portable
    /// tools, IDEs, msys...) from the scan: a folder holding both an .exe and a .dll is a program
    /// folder, and so is a folder whose bin/Binaries subfolder is one. Everything inside belongs to the
    /// program. Projects' build output is treated the same way once the tree walk has recognised it.
    /// </summary>
    private sealed class ApplicationTrees(ConcurrentDictionary<FolderNode, int> binaries, HashSet<FolderNode> containers)
    {
        public const int Executable = 1;
        public const int Library = 2;

        private static readonly FrozenSet<string> BinaryFolderNames =
            new[] { "bin", "bin64", "x64", "Binaries", "Win64" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<FolderNode, bool> _roots = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<FolderNode, bool> _inside = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<FolderNode> _generated = new(ReferenceEqualityComparer.Instance);

        /// <summary>Marks a project's build output (Library, node_modules...): treated like program files.</summary>
        public void AddGeneratedTree(FolderNode folder) => _generated.Add(folder);

        public bool IsApplicationRoot(FolderNode folder)
        {
            if (!_roots.TryGetValue(folder, out var isRoot))
            {
                isRoot = !containers.Contains(folder)
                    && (IsProgramFolder(folder)
                        || folder.Children.Any(c => BinaryFolderNames.Contains(c.Name) && (IsProgramFolder(c) || c.Children.Any(IsProgramFolder))));
                _roots[folder] = isRoot;
            }

            return isRoot;
        }

        public bool IsInsideApplication(FolderNode folder)
        {
            var chain = new List<FolderNode>();
            var inside = false;
            for (var node = folder; node is not null; node = node.Parent)
            {
                if (_inside.TryGetValue(node, out var known))
                {
                    inside = known;
                    break;
                }

                chain.Add(node);
                if (_generated.Contains(node) || IsApplicationRoot(node))
                {
                    inside = true;
                    break;
                }
            }

            foreach (var node in chain)
            {
                _inside[node] = inside;
            }

            return inside;
        }

        private bool IsProgramFolder(FolderNode folder) =>
            binaries.TryGetValue(folder, out var kinds) && kinds == (Executable | Library);
    }

    private sealed class FolderContext
    {
        public LocationRule? Rule { get; set; }

        public string? RuleFolder { get; set; }

        public bool IsRuleFolderItself { get; set; }

        public LocationRule[] FileRules { get; init; } = [];

        /// <summary>Set for AppData/ProgramData folders: the application folder they belong to.</summary>
        public string? AppRoot { get; set; }

        public bool InDownloads { get; init; }

        public bool InShortcutFolder { get; init; }

        /// <summary>User files: eligible as large, unused or duplicate files.</summary>
        public bool InUserArea { get; set; }
    }

    /// <summary>Running totals for one folder-contents candidate.</summary>
    private sealed class Aggregate(string ruleId, CleanupCategory category, RiskLevel level, string title, string path, CandidateKind kind, ContentFilter? filter)
    {
        private long _size;
        private long _count;
        private long _latestTicks;

        public void Add(long size, DateTime lastWriteUtc)
        {
            Interlocked.Add(ref _size, size);
            Interlocked.Increment(ref _count);
            var ticks = lastWriteUtc.Ticks;
            var current = Interlocked.Read(ref _latestTicks);
            while (ticks > current)
            {
                var previous = Interlocked.CompareExchange(ref _latestTicks, ticks, current);
                if (previous == current)
                {
                    break;
                }

                current = previous;
            }
        }

        public CleanupCandidate ToCandidate() => new()
        {
            Path = path,
            Kind = kind,
            Category = category,
            Level = level,
            RuleId = ruleId,
            Title = title,
            Filter = filter,
            Size = Interlocked.Read(ref _size),
            FileCount = Interlocked.Read(ref _count),
            LastWriteTimeUtc = new DateTime(Interlocked.Read(ref _latestTicks), DateTimeKind.Utc),
        };
    }

    /// <summary>Per-file locks that keep files out of folder-contents totals (e.g. <c>.blend</c> autosaves in Temp).</summary>
    private sealed class FileLockFilter
    {
        private readonly string[] _extensions;
        private readonly HashSet<string> _files;

        public FileLockFilter(IEnumerable<ExclusionRule> rules)
        {
            var enabled = rules.Where(r => r.IsEnabled).ToList();
            _extensions = enabled
                .Where(r => r.Kind == ExclusionKind.Extension)
                .Select(r => ExclusionRuleValidator.TryNormalizeExtension(r.Value, out var e) ? e : null)
                .OfType<string>()
                .ToArray();
            _files = enabled
                .Where(r => r.Kind == ExclusionKind.File)
                .Select(r => ExclusionRuleValidator.TryResolvePath(r.Value, out var p) ? p : null)
                .OfType<string>()
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        public bool IsLocked(string directory, string name)
        {
            foreach (var extension in _extensions)
            {
                if (name.Length > extension.Length && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return _files.Count > 0 && _files.Contains(Path.Join(directory, name));
        }
    }
}
