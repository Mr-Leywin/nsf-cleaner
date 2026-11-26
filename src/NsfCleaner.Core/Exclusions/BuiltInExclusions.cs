using NsfCleaner.Core.Paths;

namespace NsfCleaner.Core.Exclusions;

/// <summary>
/// The exclusions every installation starts with. They are defined here in code — not
/// stored in the settings file — and resolved from <see cref="SystemPaths"/> each run, so
/// they follow moved/redirected folders and pick up new defaults after an update.
/// Users can disable them or change their mode; those overrides are what gets stored.
/// </summary>
public static class BuiltInExclusions
{
    public const string IdPrefix = "builtin.";

    public const string PersonalDesktopId = IdPrefix + "personal.desktop";
    public const string PersonalDocumentsId = IdPrefix + "personal.documents";
    public const string PersonalPicturesId = IdPrefix + "personal.pictures";
    public const string PersonalVideosId = IdPrefix + "personal.videos";
    public const string PersonalMusicId = IdPrefix + "personal.music";
    public const string GitRepositoriesId = IdPrefix + "projects.git";

    /// <summary>Project and design file types protected by default.</summary>
    public static readonly IReadOnlyList<string> ProtectedExtensions = [".blend", ".unity", ".cs", ".java", ".py", ".psd"];

    /// <summary>Rebuildable caches inside a Chromium "User Data" folder; everything else there is profile data.</summary>
    internal static readonly string[] ChromiumCacheSubpaths =
    [
        @"*\Cache", @"*\Code Cache", @"*\GPUCache", @"*\DawnCache", @"*\DawnGraphiteCache", @"*\DawnWebGPUCache",
        "ShaderCache", "GrShaderCache", "GraphiteDawnCache",
    ];

    /// <summary>
    /// GPU drivers keep shader caches under LocalLow next to game saves. The caches are rebuilt
    /// automatically, so they stay cleanable while the rest of LocalLow is locked.
    /// </summary>
    internal static readonly string[] LocalLowShaderCacheSubpaths =
    [
        @"NVIDIA\PerDriverVersion\DXCache", @"NVIDIA\PerDriverVersion\GLCache", @"Intel\ShaderCache",
    ];

    /// <summary>Opera keeps the profile directly in its folder (plus side profiles).</summary>
    internal static readonly string[] OperaCacheSubpaths =
    [
        "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache",
        "ShaderCache", "GrShaderCache", "GraphiteDawnCache",
        @"*\Cache", @"*\Code Cache", @"*\GPUCache",
        @"_side_profiles\*\Cache", @"_side_profiles\*\Code Cache", @"_side_profiles\*\GPUCache",
    ];

    public static IReadOnlyList<ExclusionRule> Create(SystemPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var rules = new List<ExclusionRule>();

        void Folder(string id, string? path, string label, string[]? allowedSubpaths = null)
        {
            if (path is not null)
            {
                rules.Add(new ExclusionRule
                {
                    Id = id.StartsWith(IdPrefix, StringComparison.Ordinal) ? id : IdPrefix + id,
                    Kind = ExclusionKind.Folder,
                    Value = path,
                    Label = label,
                    IsBuiltIn = true,
                    AllowedSubpaths = allowedSubpaths ?? [],
                });
            }
        }

        // Personal folders: scanned (read-only analysis), never cleaned automatically.
        Folder(PersonalDesktopId, paths.Desktop, "Masaüstü");
        Folder(PersonalDocumentsId, paths.Documents, "Belgeler");
        Folder(PersonalPicturesId, paths.Pictures, "Resimler");
        Folder(PersonalVideosId, paths.Videos, "Videolar");
        Folder(PersonalMusicId, paths.Music, "Müzik");

        // Game saves and mods.
        Folder("games.saved-games", paths.SavedGames, "Kayıtlı Oyunlar");
        Folder("games.my-games", Join(paths.Documents, "My Games"), @"Belgeler\My Games (oyun kayıtları)");
        Folder("games.minecraft-saves", Join(paths.RoamingAppData, @".minecraft\saves"), "Minecraft dünyaları");
        Folder("games.minecraft-mods", Join(paths.RoamingAppData, @".minecraft\mods"), "Minecraft modları");
        Folder("games.locallow", paths.LocalLowAppData, @"AppData\LocalLow (Unity oyun kayıtları)", LocalLowShaderCacheSubpaths);

        // Browser profiles: passwords, cookies, bookmarks, extensions, sessions. Caches stay cleanable.
        Folder("browser.chrome", Join(paths.LocalAppData, @"Google\Chrome\User Data"), "Chrome profil verileri", ChromiumCacheSubpaths);
        Folder("browser.edge", Join(paths.LocalAppData, @"Microsoft\Edge\User Data"), "Edge profil verileri", ChromiumCacheSubpaths);
        Folder("browser.brave", Join(paths.LocalAppData, @"BraveSoftware\Brave-Browser\User Data"), "Brave profil verileri", ChromiumCacheSubpaths);
        Folder("browser.opera", Join(paths.RoamingAppData, @"Opera Software\Opera Stable"), "Opera profil verileri", OperaCacheSubpaths);
        Folder("browser.opera-gx", Join(paths.RoamingAppData, @"Opera Software\Opera GX Stable"), "Opera GX profil verileri", OperaCacheSubpaths);
        Folder("browser.firefox", Join(paths.RoamingAppData, @"Mozilla\Firefox\Profiles"), "Firefox profil verileri");

        // Active code and design projects.
        rules.Add(new ExclusionRule
        {
            Id = GitRepositoriesId,
            Kind = ExclusionKind.GitRepositories,
            Label = "Git depolarındaki kaynak dosyalar (derleme çıktıları hariç)",
            IsBuiltIn = true,
        });

        foreach (var extension in ProtectedExtensions)
        {
            rules.Add(new ExclusionRule
            {
                Id = $"{IdPrefix}projects.ext{extension}",
                Kind = ExclusionKind.Extension,
                Value = extension,
                Label = "Proje / tasarım dosyası",
                IsBuiltIn = true,
            });
        }

        return rules;
    }

    private static string? Join(string? root, string relative) => root is null ? null : Path.Join(root, relative);
}
