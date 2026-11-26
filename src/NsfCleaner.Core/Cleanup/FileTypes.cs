using System.Collections.Frozen;

namespace NsfCleaner.Core.Cleanup;

/// <summary>Build systems recognised from a file in the project folder.</summary>
[Flags]
internal enum ProjectMarkers
{
    None = 0,
    DotNet = 1 << 0,
    Node = 1 << 1,
    Rust = 1 << 2,
    Maven = 1 << 3,
    Gradle = 1 << 4,
    CMake = 1 << 5,
    Unity = 1 << 6, // recognised from the Assets + ProjectSettings folders, not a file
}

/// <summary>File names, extensions and folder names the classifier reasons about.</summary>
internal static class FileTypes
{
    public static readonly FrozenSet<string> LogExtensions = Set(".log", ".etl");

    public static readonly FrozenSet<string> DumpExtensions = Set(".dmp", ".mdmp", ".hdmp");

    /// <summary>Setup programs and archives: usually not needed once installed / extracted.</summary>
    public static readonly FrozenSet<string> InstallerAndArchiveExtensions = Set(
        ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle",
        ".zip", ".rar", ".7z", ".iso", ".img", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".zst", ".cab");

    /// <summary>
    /// Folder names whose contents belong to installed programs and games (or to package
    /// managers): never offered as large/unused/duplicate files or empty folders, and never
    /// searched for build output. Folders whose name starts with a dot are treated the same.
    /// </summary>
    public static readonly FrozenSet<string> ApplicationContentFolders = Set(
        "Program Files", "Program Files (x86)", "Windows", "ProgramData", "WindowsApps", "$Recycle.Bin",
        "steamapps", "SteamLibrary", "Epic Games", "Riot Games", "XboxGames", "GOG Galaxy", "GOG Games",
        "Origin Games", "EA Games", "Ubisoft Game Launcher", "Battle.net",
        "node_modules", "site-packages", "venv", "saves", "Instances");

    /// <summary>Folders that are always rebuildable caches, wherever they are.</summary>
    public static readonly FrozenSet<string> UniversalBuildCaches = Set("__pycache__", ".pytest_cache", ".mypy_cache", ".ruff_cache");

    private static readonly (ProjectMarkers Marker, string[] Outputs)[] BuildOutputs =
    [
        (ProjectMarkers.DotNet, ["bin", "obj"]),
        (ProjectMarkers.Node, ["node_modules", "dist", "build", ".next", ".nuxt", ".parcel-cache", ".turbo", ".angular", ".svelte-kit"]),
        (ProjectMarkers.Rust, ["target"]),
        (ProjectMarkers.Maven, ["target"]),
        (ProjectMarkers.Gradle, ["build", ".gradle"]),
        (ProjectMarkers.CMake, ["build", "out"]),
        (ProjectMarkers.Unity, ["Library", "Temp", "obj", "Logs"]),
    ];

    /// <summary>Every folder name that can be build output of some project type.</summary>
    public static readonly FrozenSet<string> AllBuildOutputNames =
        BuildOutputs.SelectMany(o => o.Outputs).Concat(UniversalBuildCaches).ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Allocation-free: called for every scanned file.</summary>
    public static ProjectMarkers MarkerOf(string fileName)
    {
        if (fileName.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
        {
            return ProjectMarkers.DotNet;
        }

        if (fileName.Length > 18)
        {
            return ProjectMarkers.None;
        }

        if (Is(fileName, "package.json"))
        {
            return ProjectMarkers.Node;
        }

        if (Is(fileName, "Cargo.toml"))
        {
            return ProjectMarkers.Rust;
        }

        if (Is(fileName, "pom.xml"))
        {
            return ProjectMarkers.Maven;
        }

        if (Is(fileName, "build.gradle") || Is(fileName, "build.gradle.kts") || Is(fileName, "settings.gradle") || Is(fileName, "settings.gradle.kts"))
        {
            return ProjectMarkers.Gradle;
        }

        return Is(fileName, "CMakeLists.txt") ? ProjectMarkers.CMake : ProjectMarkers.None;
    }

    /// <summary>Is <paramref name="folderName"/> build output for a project with these markers?</summary>
    public static bool IsBuildOutput(string folderName, ProjectMarkers markers)
    {
        if (UniversalBuildCaches.Contains(folderName))
        {
            return true;
        }

        if (markers.HasFlag(ProjectMarkers.CMake) && folderName.StartsWith("cmake-build-", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var (marker, outputs) in BuildOutputs)
        {
            if (markers.HasFlag(marker) && outputs.Contains(folderName, StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Extension match as the exclusion rules do it (multi-part extensions such as <c>.tar.gz</c> too).</summary>
    public static bool HasExtension(string fileName, FrozenSet<string> extensions)
    {
        var dot = fileName.LastIndexOf('.');
        return dot > 0 && extensions.GetAlternateLookup<ReadOnlySpan<char>>().Contains(fileName.AsSpan(dot));
    }

    private static bool Is(string fileName, string expected) => fileName.Equals(expected, StringComparison.OrdinalIgnoreCase);

    private static FrozenSet<string> Set(params string[] values) => values.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
}
