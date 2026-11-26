using System.Diagnostics;

namespace NsfCleaner.UI.Services;

/// <summary>
/// A program whose cache NSF Cleaner can clean. While it runs, some of its cache files are
/// in use (they are skipped) and cleaning under it can disturb the open session.
/// </summary>
/// <param name="Name">Display name.</param>
/// <param name="RuleIds">Cleanup rules that clean this program's files.</param>
/// <param name="ProcessNames">Executable names without ".exe".</param>
public sealed record KnownApp(string Name, IReadOnlyList<string> RuleIds, IReadOnlyList<string> ProcessNames)
{
    public static IReadOnlyList<KnownApp> All { get; } =
    [
        new("Google Chrome", ["browser.chrome"], ["chrome"]),
        new("Microsoft Edge", ["browser.edge"], ["msedge"]),
        new("Brave", ["browser.brave"], ["brave"]),
        new("Opera", ["browser.opera", "browser.opera-gx"], ["opera"]),
        new("Firefox", ["browser.firefox"], ["firefox"]),
        new("Discord", ["app.discord"], ["Discord", "DiscordPTB", "DiscordCanary"]),
        new("Spotify", ["app.spotify"], ["Spotify"]),
        new("Steam", ["app.steam", "gpu.steam"], ["steam", "steamwebhelper"]),
        new("Epic Games Launcher", ["app.epic"], ["EpicGamesLauncher"]),
        new("Riot Client", ["app.riot"], ["RiotClientServices", "Riot Client"]),
        new("Unity", ["app.unity"], ["Unity", "Unity Hub"]),
        new("Visual Studio Code", ["ide.vscode"], ["Code"]),
        new("JetBrains IDE", ["ide.jetbrains"], ["idea64", "rider64", "pycharm64", "webstorm64", "clion64", "goland64", "phpstorm64", "rustrover64", "datagrip64", "studio64"]),
        new("Visual Studio", ["ide.visualstudio"], ["devenv"]),
    ];
}

/// <summary>Finds programs that are open and whose caches are about to be cleaned.</summary>
public interface IRunningAppsDetector
{
    /// <summary>Running programs among <see cref="KnownApp.All"/>; only those touched by <paramref name="ruleIds"/> when given.</summary>
    IReadOnlyList<KnownApp> FindRunning(IEnumerable<string>? ruleIds = null);
}

/// <inheritdoc cref="IRunningAppsDetector" />
public sealed class RunningAppsDetector : IRunningAppsDetector
{
    private readonly Func<string, bool> _isRunning;

    public RunningAppsDetector()
        : this(IsProcessRunning)
    {
    }

    /// <param name="isRunning">Answers "is a process with this name running?" (for tests).</param>
    public RunningAppsDetector(Func<string, bool> isRunning) => _isRunning = isRunning;

    public IReadOnlyList<KnownApp> FindRunning(IEnumerable<string>? ruleIds = null)
    {
        var wanted = ruleIds?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return KnownApp.All
            .Where(app => wanted is null || app.RuleIds.Any(wanted.Contains))
            .Where(app => app.ProcessNames.Any(_isRunning))
            .ToList();
    }

    private static bool IsProcessRunning(string name)
    {
        var processes = Process.GetProcessesByName(name);
        foreach (var process in processes)
        {
            process.Dispose();
        }

        return processes.Length > 0;
    }
}
