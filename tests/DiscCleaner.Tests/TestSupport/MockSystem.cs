using DiscCleaner.Core.Paths;

namespace DiscCleaner.Tests.TestSupport;

/// <summary>
/// A miniature Windows layout (Windows, Program Files, ProgramData, Users...) inside an
/// isolated temp directory, with <see cref="Paths"/> pointing into it. Lets protection and
/// exclusion rules be exercised end to end without touching real system folders.
/// </summary>
internal sealed class MockSystem : IDisposable
{
    private readonly TempDirectory _root = new();

    public MockSystem()
    {
        string[] folders =
        [
            @"Windows\System32", @"Windows\Temp", @"Windows\SoftwareDistribution\Download",
            "Program Files", "Program Files (x86)", "ProgramData",
            @"Users\me\AppData\Local\Temp", @"Users\me\AppData\Roaming", @"Users\me\AppData\LocalLow",
            @"Users\me\Desktop", @"Users\me\Documents", @"Users\me\Pictures", @"Users\me\Videos",
            @"Users\me\Music", @"Users\me\Downloads", @"Users\me\Saved Games",
            @"Users\me\AppData\Local\DiscCleaner", @"Users\Public",
        ];
        foreach (var folder in folders)
        {
            Directory.CreateDirectory(At(folder));
        }

        Paths = new SystemPaths
        {
            WindowsDirectory = At("Windows"),
            ProgramFiles = At("Program Files"),
            ProgramFilesX86 = At("Program Files (x86)"),
            ProgramData = At("ProgramData"),
            UsersRoot = At("Users"),
            UserProfile = At(@"Users\me"),
            PublicProfile = At(@"Users\Public"),
            LocalAppData = At(@"Users\me\AppData\Local"),
            RoamingAppData = At(@"Users\me\AppData\Roaming"),
            LocalLowAppData = At(@"Users\me\AppData\LocalLow"),
            Temp = At(@"Users\me\AppData\Local\Temp"),
            Desktop = At(@"Users\me\Desktop"),
            Documents = At(@"Users\me\Documents"),
            Pictures = At(@"Users\me\Pictures"),
            Videos = At(@"Users\me\Videos"),
            Music = At(@"Users\me\Music"),
            Downloads = At(@"Users\me\Downloads"),
            SavedGames = At(@"Users\me\Saved Games"),
            AppDataDirectory = At(@"Users\me\AppData\Local\DiscCleaner"),
            AppExecutable = At(@"Tools\DiscCleaner.exe"),
        };
    }

    public string RootPath => _root.Path;

    public SystemPaths Paths { get; }

    /// <summary>Absolute path of a location inside the mock system.</summary>
    public string At(string relativePath) => _root.Combine(relativePath);

    public string CreateFile(string relativePath, string content = "x") => _root.CreateFile(relativePath, content);

    public string CreateDirectory(string relativePath)
    {
        var path = At(relativePath);
        Directory.CreateDirectory(path);
        return path;
    }

    public void Dispose() => _root.Dispose();
}
