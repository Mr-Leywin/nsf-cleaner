using NsfCleaner.Core.Exclusions;
using NsfCleaner.Core.Models;
using NsfCleaner.Core.Paths;

namespace NsfCleaner.Core.Cleanup;

/// <summary>
/// The known cleanable locations (Level 1 and 2), resolved from <see cref="SystemPaths"/> so
/// they follow the machine's real folders. Browser and LocalLow cache patterns come from
/// <see cref="BuiltInExclusions"/>, so what is offered here is exactly what is unlocked there.
/// </summary>
internal static class CleanupCatalog
{
    private static readonly TimeSpan TempMinAge = TimeSpan.FromDays(1);

    public static IReadOnlyList<LocationRule> Create(SystemPaths paths)
    {
        var rules = new List<LocationRule>();
        var local = paths.LocalAppData;
        var roaming = paths.RoamingAppData;
        var localLow = paths.LocalLowAppData;
        var windows = paths.WindowsDirectory;
        var programData = paths.ProgramData;

        void Add(string id, CleanupCategory category, RiskLevel level, string title, string? root, string pattern = "", ContentFilter? filter = null)
        {
            if (root is not null)
            {
                rules.Add(new LocationRule
                {
                    Id = id,
                    Category = category,
                    Level = level,
                    Title = title,
                    Root = root,
                    Pattern = pattern.Split('\\', StringSplitOptions.RemoveEmptyEntries),
                    Filter = filter,
                });
            }
        }

        void Safe(string id, CleanupCategory category, string title, string? root, string pattern = "", ContentFilter? filter = null) =>
            Add(id, category, RiskLevel.Safe, title, root, pattern, filter);

        void Cache(string id, CleanupCategory category, string title, string? root, params string[] patterns)
        {
            foreach (var pattern in patterns.DefaultIfEmpty(""))
            {
                Add(id, category, RiskLevel.Regenerable, title, root, pattern);
            }
        }

        void Anywhere(string id, CleanupCategory category, string title, params string[] segments) =>
            rules.Add(new LocationRule
            {
                Id = id,
                Category = category,
                Level = RiskLevel.Regenerable,
                Title = title,
                Anywhere = segments,
            });

        // ----- Level 1: definitely unnecessary -----
        var oldEnough = new ContentFilter { MinAge = TempMinAge };
        Safe("temp.user", CleanupCategory.TempFiles, "Geçici dosyalar (1 günden eski)", paths.Temp, filter: oldEnough);
        if (local is not null && (paths.Temp is null || !PathComparison.AreEqual(paths.Temp, Path.Join(local, "Temp"))))
        {
            Safe("temp.local", CleanupCategory.TempFiles, "Geçici dosyalar (1 günden eski)", Path.Join(local, "Temp"), filter: oldEnough);
        }

        Safe("temp.windows", CleanupCategory.TempFiles, "Windows geçici dosyaları (1 günden eski)", windows, "Temp", oldEnough);
        Safe("windows-update.download", CleanupCategory.WindowsUpdate, "Windows Update indirme artıkları", windows, @"SoftwareDistribution\Download");
        Safe("delivery-optimization", CleanupCategory.DeliveryOptimization, "Teslim İyileştirme önbelleği", windows, @"SoftwareDistribution\DeliveryOptimization");
        Safe("delivery-optimization", CleanupCategory.DeliveryOptimization, "Teslim İyileştirme önbelleği", windows,
            @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache");
        Safe("prefetch", CleanupCategory.Prefetch, "Prefetch dosyaları", windows, "Prefetch", new ContentFilter { Extensions = [".pf"] });
        Safe("thumbnail-cache", CleanupCategory.ThumbnailCache, "Küçük resim ve simge önbelleği", local, @"Microsoft\Windows\Explorer",
            new ContentFilter { NamePatterns = ["thumbcache_*.db", "iconcache_*.db"], Recursive = false });

        Safe("crash-dumps", CleanupCategory.CrashDumps, "Çökme dökümleri", local, "CrashDumps");
        Safe("crash-dumps", CleanupCategory.CrashDumps, "Çökme dökümleri", windows, "Minidump");
        Safe("crash-dumps", CleanupCategory.CrashDumps, "Çekirdek hata raporları", windows, "LiveKernelReports");
        foreach (var queue in new[] { "ReportArchive", "ReportQueue", "Temp" })
        {
            Safe("error-reports", CleanupCategory.CrashDumps, "Windows hata raporları", programData, $@"Microsoft\Windows\WER\{queue}");
            Safe("error-reports", CleanupCategory.CrashDumps, "Windows hata raporları", local, $@"Microsoft\Windows\WER\{queue}");
        }

        if (windows is not null)
        {
            rules.Add(new LocationRule
            {
                Id = "crash-dumps.memory",
                Category = CleanupCategory.CrashDumps,
                Level = RiskLevel.Safe,
                Title = "Sistem bellek dökümü (MEMORY.DMP)",
                File = Path.Join(windows, "MEMORY.DMP"),
            });
        }

        // ----- Level 2: caches that are rebuilt automatically -----
        Cache("browser.chrome", CleanupCategory.BrowserCache, "Chrome önbelleği", Join(local, @"Google\Chrome\User Data"), BuiltInExclusions.ChromiumCacheSubpaths);
        Cache("browser.edge", CleanupCategory.BrowserCache, "Edge önbelleği", Join(local, @"Microsoft\Edge\User Data"), BuiltInExclusions.ChromiumCacheSubpaths);
        Cache("browser.brave", CleanupCategory.BrowserCache, "Brave önbelleği", Join(local, @"BraveSoftware\Brave-Browser\User Data"), BuiltInExclusions.ChromiumCacheSubpaths);
        foreach (var (id, folder, name) in new[] { ("browser.opera", "Opera Stable", "Opera"), ("browser.opera-gx", "Opera GX Stable", "Opera GX") })
        {
            Cache(id, CleanupCategory.BrowserCache, $"{name} önbelleği", Join(roaming, $@"Opera Software\{folder}"), BuiltInExclusions.OperaCacheSubpaths);
            Cache(id, CleanupCategory.BrowserCache, $"{name} önbelleği", Join(local, $@"Opera Software\{folder}"), BuiltInExclusions.OperaCacheSubpaths);
        }

        Cache("browser.firefox", CleanupCategory.BrowserCache, "Firefox önbelleği", Join(local, @"Mozilla\Firefox\Profiles"), @"*\cache2", @"*\startupCache");

        Cache("gpu.nvidia", CleanupCategory.GpuShaderCache, "NVIDIA gölgelendirici önbelleği", local, @"NVIDIA\DXCache", @"NVIDIA\GLCache", @"NVIDIA Corporation\NV_Cache");
        Cache("gpu.nvidia", CleanupCategory.GpuShaderCache, "NVIDIA gölgelendirici önbelleği", programData, @"NVIDIA Corporation\NV_Cache");
        Cache("gpu.locallow", CleanupCategory.GpuShaderCache, "GPU gölgelendirici önbelleği", localLow, BuiltInExclusions.LocalLowShaderCacheSubpaths);
        Cache("gpu.amd", CleanupCategory.GpuShaderCache, "AMD gölgelendirici önbelleği", local, @"AMD\DxCache", @"AMD\DxcCache", @"AMD\VkCache", @"AMD\GLCache", @"AMD\Dx9Cache");
        Cache("gpu.intel", CleanupCategory.GpuShaderCache, "Intel gölgelendirici önbelleği", local, @"Intel\ShaderCache");
        Cache("gpu.directx", CleanupCategory.GpuShaderCache, "DirectX gölgelendirici önbelleği", local, "D3DSCache");
        Anywhere("gpu.steam", CleanupCategory.GpuShaderCache, "Steam oyun gölgelendirici önbelleği", "steamapps", "shadercache");

        foreach (var discord in new[] { "discord", "discordptb", "discordcanary" })
        {
            Cache("app.discord", CleanupCategory.AppCache, "Discord önbelleği", roaming, $@"{discord}\Cache", $@"{discord}\Code Cache", $@"{discord}\GPUCache");
        }

        Cache("app.spotify", CleanupCategory.AppCache, "Spotify önbelleği", local, @"Spotify\Storage", @"Packages\SpotifyAB.SpotifyMusic_*\LocalCache\Spotify\Data");
        Cache("app.steam", CleanupCategory.AppCache, "Steam web önbelleği", local, @"Steam\htmlcache");
        Anywhere("app.steam", CleanupCategory.AppCache, "Steam web önbelleği", "appcache", "httpcache");
        Anywhere("app.steam", CleanupCategory.AppCache, "Steam günlükleri ve dökümleri", "Steam", "logs");
        Anywhere("app.steam", CleanupCategory.AppCache, "Steam günlükleri ve dökümleri", "Steam", "dumps");
        Cache("app.epic", CleanupCategory.AppCache, "Epic Games Launcher önbelleği", local, @"EpicGamesLauncher\Saved\webcache*", @"EpicGamesLauncher\Saved\Logs");
        Cache("app.riot", CleanupCategory.AppCache, "Riot Client önbelleği ve günlükleri", local, @"Riot Games\Riot Client\Logs", @"Riot Games\Riot Client\Cache");
        Cache("app.unity", CleanupCategory.AppCache, "Unity önbelleği", local, @"Unity\cache");

        Cache("ide.vscode", CleanupCategory.IdeCache, "VS Code önbelleği", roaming,
            @"Code\Cache", @"Code\CachedData", @"Code\Code Cache", @"Code\GPUCache", @"Code\CachedExtensionVSIXs", @"Code\logs");
        Cache("ide.jetbrains", CleanupCategory.IdeCache, "JetBrains IDE önbelleği", local, @"JetBrains\*\caches", @"JetBrains\*\log");
        Cache("ide.visualstudio", CleanupCategory.IdeCache, "Visual Studio bileşen önbelleği", local, @"Microsoft\VisualStudio\*\ComponentModelCache");

        Cache("pkg.npm", CleanupCategory.PackageCache, "npm paket önbelleği", local, "npm-cache");
        Cache("pkg.yarn", CleanupCategory.PackageCache, "Yarn paket önbelleği", local, @"Yarn\Cache");
        Cache("pkg.pip", CleanupCategory.PackageCache, "pip paket önbelleği", local, @"pip\cache");
        Cache("pkg.nuget", CleanupCategory.PackageCache, "NuGet paket önbelleği", paths.UserProfile, @".nuget\packages");
        Cache("pkg.nuget", CleanupCategory.PackageCache, "NuGet paket önbelleği", local, @"NuGet\v3-cache", @"NuGet\plugins-cache");
        Cache("pkg.gradle", CleanupCategory.PackageCache, "Gradle önbelleği", paths.UserProfile, @".gradle\caches");
        Cache("pkg.go", CleanupCategory.PackageCache, "Go derleme önbelleği", local, "go-build");

        return rules;
    }

    /// <summary>First folder names under the AppData roots that the catalog knows (never "orphaned").</summary>
    public static IReadOnlyCollection<string> KnownApplicationFolders(IEnumerable<LocationRule> rules, SystemPaths paths)
    {
        var roots = new[] { paths.LocalAppData, paths.RoamingAppData, paths.LocalLowAppData, paths.ProgramData }.OfType<string>().ToArray();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in rules)
        {
            if (rule.Root is null || rule.Pattern.Length == 0)
            {
                continue;
            }

            foreach (var root in roots)
            {
                if (PathComparison.IsSameOrUnder(rule.Root, root))
                {
                    var relative = PathComparison.RelativeSegments(rule.Root, root);
                    names.Add(relative.Length > 0 ? relative[0] : rule.Pattern[0]);
                }
            }
        }

        return names;
    }

    private static string? Join(string? root, string relative) => root is null ? null : Path.Join(root, relative);
}
