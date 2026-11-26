using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Config;
using NsfCleaner.Core.Drives;
using NsfCleaner.Core.Exclusions;
using NsfCleaner.Core.Models;
using NsfCleaner.Core.Protection;
using NsfCleaner.Core.Scanning;
using NsfCleaner.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace NsfCleaner.Tests.Cleanup;

/// <summary>
/// Scan + classification of a miniature Windows layout in a temp directory. Nothing is
/// deleted; real disks are not read (the Recycle Bin and installed software are faked).
/// </summary>
public class CleanupAnalysisTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Temp_files_older_than_a_day_are_safe_recent_and_locked_ones_are_left_out()
    {
        using var mock = new MockSystem();
        Old(mock.CreateFile(@"Users\me\AppData\Local\Temp\old.tmp", new string('x', 100)), 3);
        Old(mock.CreateFile(@"Users\me\AppData\Local\Temp\sub\old2.tmp", new string('x', 50)), 2);
        mock.CreateFile(@"Users\me\AppData\Local\Temp\new.tmp", new string('x', 1000));
        Old(mock.CreateFile(@"Users\me\AppData\Local\Temp\autosave.blend", new string('x', 70)), 3);

        var report = await AnalyzeAsync(mock);

        var temp = Single(report, "temp.user");
        Assert.Equal(mock.At(@"Users\me\AppData\Local\Temp"), temp.Path, ignoreCase: true);
        Assert.Equal(CandidateKind.FolderContents, temp.Kind);
        Assert.Equal(RiskLevel.Safe, temp.Level);
        Assert.Equal(150, temp.Size);
        Assert.Equal(2, temp.FileCount);
        Assert.Equal(TimeSpan.FromDays(1), temp.Filter!.MinAge);
        Assert.True(temp.IsPreselected);
    }

    [Fact]
    public async Task Windows_cleanup_locations_are_found_and_the_rest_of_Windows_is_not()
    {
        using var mock = new MockSystem();
        Old(mock.CreateFile(@"Windows\Temp\setup.log", "abc"), 5);
        mock.CreateFile(@"Windows\SoftwareDistribution\Download\abc\update.cab", "update");
        mock.CreateFile(@"Windows\Prefetch\APP.EXE-1234.pf", "pf");
        mock.CreateFile(@"Windows\Prefetch\Layout.ini", "layout");
        mock.CreateFile(@"Windows\Minidump\112624-01.dmp", "dump");
        mock.CreateFile(@"Windows\MEMORY.DMP", "memory");
        mock.CreateFile(@"Windows\System32\kernel32.dll", new string('x', 5000));

        var report = await AnalyzeAsync(mock);

        Assert.Equal(3, Single(report, "temp.windows").Size);
        Assert.Equal(6, Single(report, "windows-update.download").Size);
        var prefetch = Single(report, "prefetch");
        Assert.Equal(2, prefetch.Size);
        Assert.Equal([".pf"], prefetch.Filter!.Extensions);
        var memory = Single(report, "crash-dumps.memory");
        Assert.Equal(CandidateKind.File, memory.Kind);
        Assert.Equal(mock.At(@"Windows\MEMORY.DMP"), memory.Path, ignoreCase: true);
        Assert.Equal(mock.At(@"Windows\Minidump"), Single(report, "crash-dumps").Path, ignoreCase: true);
        Assert.DoesNotContain(report.Candidates, c => c.Path.Contains("System32", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Thumbnail_cache_takes_only_the_cache_files_next_to_it()
    {
        using var mock = new MockSystem();
        mock.CreateFile(@"Users\me\AppData\Local\Microsoft\Windows\Explorer\thumbcache_256.db", "12345");
        mock.CreateFile(@"Users\me\AppData\Local\Microsoft\Windows\Explorer\iconcache_32.db", "123");
        mock.CreateFile(@"Users\me\AppData\Local\Microsoft\Windows\Explorer\other.dat", "123456789");
        mock.CreateFile(@"Users\me\AppData\Local\Microsoft\Windows\Explorer\sub\thumbcache_1.db", "123456789");

        var report = await AnalyzeAsync(mock);

        var thumbnails = Single(report, "thumbnail-cache");
        Assert.Equal(8, thumbnails.Size);
        Assert.False(thumbnails.Filter!.Recursive);
    }

    [Fact]
    public async Task Browser_app_and_GPU_caches_are_rebuildable_and_unlocked_while_profiles_and_saves_stay_out()
    {
        using var mock = new MockSystem();
        mock.CreateFile(@"Users\me\AppData\Local\Google\Chrome\User Data\Default\Cache\Cache_Data\f_0001", new string('x', 500));
        mock.CreateFile(@"Users\me\AppData\Local\Google\Chrome\User Data\Default\Preferences", "{}");
        mock.CreateFile(@"Users\me\AppData\LocalLow\NVIDIA\PerDriverVersion\DXCache\shader.bin", new string('x', 40));
        mock.CreateFile(@"Users\me\AppData\LocalLow\Studio\Game\save.dat", "save");
        mock.CreateFile(@"Users\me\AppData\Roaming\discord\Cache\Cache_Data\data_1", new string('x', 30));
        mock.CreateFile(@"Games\SteamLibrary\steamapps\shadercache\730\fozpipelinesv6\cache.foz", new string('x', 20));
        mock.CreateFile(@"Users\me\AppData\Local\npm-cache\_cacache\index", new string('x', 10));

        var report = await AnalyzeAsync(mock);

        var chrome = Single(report, "browser.chrome");
        Assert.Equal(mock.At(@"Users\me\AppData\Local\Google\Chrome\User Data\Default\Cache"), chrome.Path, ignoreCase: true);
        Assert.Equal(RiskLevel.Regenerable, chrome.Level);
        Assert.Equal(500, chrome.Size);

        foreach (var (rule, path) in new[]
                 {
                     ("browser.chrome", @"Users\me\AppData\Local\Google\Chrome\User Data\Default\Cache"),
                     ("gpu.locallow", @"Users\me\AppData\LocalLow\NVIDIA\PerDriverVersion\DXCache"),
                     ("app.discord", @"Users\me\AppData\Roaming\discord\Cache"),
                     ("gpu.steam", @"Games\SteamLibrary\steamapps\shadercache"),
                     ("pkg.npm", @"Users\me\AppData\Local\npm-cache"),
                 })
        {
            var candidate = Single(report, rule);
            Assert.Equal(mock.At(path), candidate.Path, ignoreCase: true);
            Assert.True(candidate.IsPreselected, rule);
        }

        Assert.DoesNotContain(report.Candidates, c => c.Path.Contains("Preferences") || c.Path.Contains(@"LocalLow\Studio"));
    }

    [Fact]
    public async Task Old_logs_and_crash_dumps_in_app_data_are_grouped_per_application()
    {
        using var mock = new MockSystem();
        Old(mock.CreateFile(@"Users\me\AppData\Local\SomeApp\logs\a.log", new string('x', 25)), 20);
        mock.CreateFile(@"Users\me\AppData\Local\SomeApp\logs\b.log", new string('x', 7));
        Old(mock.CreateFile(@"Users\me\AppData\Local\SomeApp\crash.dmp", new string('x', 9)), 1);
        mock.CreateFile(@"Users\me\AppData\Local\SomeApp\data.db", "data");
        Old(mock.CreateFile(@"Projects\notes\changes.log", "old log outside app data"), 100);

        var report = await AnalyzeAsync(mock);

        var logs = Single(report, "logs");
        Assert.Equal(mock.At(@"Users\me\AppData\Local\SomeApp"), logs.Path, ignoreCase: true);
        Assert.Equal(CleanupCategory.OldLogs, logs.Category);
        Assert.Equal(25, logs.Size);
        Assert.Equal(TimeSpan.FromDays(14), logs.Filter!.MinAge);
        var dumps = Single(report, "dumps");
        Assert.Equal(logs.Path, dumps.Path);
        Assert.Equal(9, dumps.Size);
        Assert.DoesNotContain(report.Candidates, c => c.Path.Contains("changes.log"));
    }

    [Fact]
    public async Task Build_output_of_inactive_projects_is_rebuildable_when_markers_age_and_git_agree()
    {
        using var mock = new MockSystem();
        Project(mock, @"Projects\Old", 60, "app.csproj", "Program.cs");
        mock.CreateFile(@"Projects\Old\bin\Debug\app.dll", new string('x', 100));
        mock.CreateFile(@"Projects\Old\obj\project.assets.json", new string('x', 10));

        Project(mock, @"Projects\Active", 1, "app.csproj");
        mock.CreateFile(@"Projects\Active\bin\app.dll", "dll");

        Project(mock, @"Projects\Web", 60, "package.json");
        mock.CreateFile(@"Projects\Web\node_modules\lib\index.js", new string('x', 50));

        Old(mock.CreateFile(@"Projects\Docs\build\notes.txt", "my notes"), 60);
        Project(mock, @"Projects\Py", 60, "main.py");
        mock.CreateFile(@"Projects\Py\__pycache__\main.cpython-312.pyc", "pyc");

        Project(mock, @"Projects\Repo", 60, "app.csproj", "package.json");
        Old(mock.CreateFile(@"Projects\Repo\.gitignore", "bin/\n/obj\n"), 60);
        Old(mock.CreateFile(@"Projects\Repo\.git\HEAD", "ref: refs/heads/main"), 60);
        mock.CreateFile(@"Projects\Repo\bin\app.dll", "dll");
        mock.CreateFile(@"Projects\Repo\obj\cache", "obj");
        Old(mock.CreateFile(@"Projects\Repo\build\build.cs", "tracked source"), 60);

        var report = await AnalyzeAsync(mock);

        var outputs = report.Candidates.Where(c => c.Category == CleanupCategory.DevBuildOutput).Select(c => c.Path).Order(StringComparer.OrdinalIgnoreCase).ToList();
        Assert.Equal(
            new[] { @"Projects\Old\bin", @"Projects\Old\obj", @"Projects\Py\__pycache__", @"Projects\Repo\bin", @"Projects\Repo\obj", @"Projects\Web\node_modules" }
                .Select(mock.At).Order(StringComparer.OrdinalIgnoreCase),
            outputs,
            StringComparer.OrdinalIgnoreCase);

        var bin = Assert.Single(report.Candidates, c => c.Path.EndsWith(@"Old\bin", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(CandidateKind.Folder, bin.Kind);
        Assert.Equal(RiskLevel.Regenerable, bin.Level);
        Assert.Equal(100, bin.Size);
        Assert.True(bin.IsSelectable);
    }

    [Fact]
    public async Task Only_old_and_truly_empty_folders_are_listed_and_the_outermost_one_only()
    {
        using var mock = new MockSystem();
        var nested = mock.CreateDirectory(@"Data\Empty2\Nested");
        Old(nested, 30);
        Old(mock.At(@"Data\Empty2"), 30);
        Old(mock.CreateDirectory(@"Data\Empty1"), 30);
        mock.CreateDirectory(@"Data\Fresh");
        Old(mock.CreateFile(@"Data\keep.txt", "x"), 30);
        Old(mock.CreateDirectory(@"Users\me\Documents\EmptyDoc"), 30);

        var report = await AnalyzeAsync(mock);

        var empty = report.Candidates.Where(c => c.Category == CleanupCategory.EmptyFolders).ToList();
        Assert.Equal(
            new[] { @"Data\Empty1", @"Data\Empty2", @"Users\me\Documents\EmptyDoc" }.Select(mock.At).Order(StringComparer.OrdinalIgnoreCase),
            empty.Select(c => c.Path).Order(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
        Assert.Equal(BuiltInExclusions.PersonalDocumentsId, empty.Single(c => c.Path.EndsWith("EmptyDoc")).Lock!.Rule.Id);
        Assert.All(empty, c => Assert.False(c.IsPreselected)); // they free no space: offered, never pre-selected
    }

    [Fact]
    public async Task Other_profiles_and_the_Default_template_are_not_this_users_files()
    {
        using var mock = new MockSystem();
        Old(mock.CreateDirectory(@"Users\Default\Desktop"), 30);
        Old(mock.CreateDirectory(@"Users\Public\Downloads\Empty"), 30);
        Old(mock.CreateDirectory(@"Users\other\Documents\Empty"), 30);
        mock.CreateFile(@"Users\other\Videos\movie.mkv", new string('x', 4 * 1024 * 1024));
        Old(mock.CreateDirectory(@"Users\me\Projects\Empty"), 30);

        var report = await AnalyzeAsync(mock, Settings(largeMb: 3));

        Assert.Equal(mock.At(@"Users\me\Projects\Empty"), Assert.Single(report.Candidates, c => c.Category == CleanupCategory.EmptyFolders).Path, ignoreCase: true);
        Assert.DoesNotContain(report.Candidates, c => c.Category == CleanupCategory.LargeFiles);
    }

    [Fact]
    public async Task Programs_installed_outside_Program_Files_are_left_alone()
    {
        using var mock = new MockSystem();
        var big = new string('x', 4 * 1024 * 1024);
        mock.CreateFile(@"Games\MyGame\MyGame.exe", "exe");
        mock.CreateFile(@"Games\MyGame\engine.dll", "dll");
        mock.CreateFile(@"Games\MyGame\Content\Paks\data.pak", big);
        Old(mock.CreateDirectory(@"Games\MyGame\Content\Movies\Empty"), 30);
        mock.CreateFile(@"Tools\IDE\bin\ide64.exe", "exe");
        mock.CreateFile(@"Tools\IDE\bin\jli.dll", "dll");
        Old(mock.CreateFile(@"Tools\IDE\plugins\lib\compiler.jar", new string('y', 2 * 1024 * 1024)), 300);
        mock.CreateFile(@"Tools\Engine\Binaries\Win64\Game-Shipping.exe", "exe");
        mock.CreateFile(@"Tools\Engine\Binaries\Win64\core.dll", "dll");
        mock.CreateFile(@"Tools\Engine\Content\level.umap", new string('z', 4 * 1024 * 1024));
        Old(mock.CreateFile(@"Users\me\Downloads\PortableGame\game.exe", "exe"), 60);
        Old(mock.CreateFile(@"Users\me\Downloads\PortableGame\UnityPlayer.dll", "dll"), 60);
        Old(mock.CreateFile(@"Users\me\Downloads\setup.exe", "installer"), 60);
        mock.CreateFile(@"Data\movie.mkv", new string('m', 4 * 1024 * 1024));

        var report = await AnalyzeAsync(mock, Settings(largeMb: 3, staleMb: 1));

        var files = report.Candidates.Where(c => c.Kind == CandidateKind.File).Select(c => c.Path).Order(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(
            new[] { @"Data\movie.mkv", @"Users\me\Downloads\setup.exe" }.Select(mock.At).Order(StringComparer.OrdinalIgnoreCase),
            files,
            StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(report.Candidates, c => c.Category == CleanupCategory.EmptyFolders);
    }

    [Fact]
    public async Task Installed_games_found_in_the_scan_keep_their_app_data_from_looking_orphaned()
    {
        using var mock = new MockSystem();
        var twoMb = new string('x', 2 * 1024 * 1024);
        mock.CreateFile(@"Games\SteamLibrary\steamapps\common\Cool Game\CoolGame.exe", "exe");
        mock.CreateFile(@"XboxGames\Forza Horizon 4\Content\game.exe", "exe");
        Old(mock.CreateFile(@"Users\me\AppData\Local\CoolGame\save.dat", twoMb), 200);
        Old(mock.CreateFile(@"Users\me\AppData\Local\ForzaHorizon4\cache.bin", twoMb), 200);
        Old(mock.CreateFile(@"Users\me\AppData\Local\GoneGame\save.dat", twoMb), 200);

        var report = await AnalyzeAsync(mock);

        var orphan = Assert.Single(report.Candidates, c => c.Category == CleanupCategory.OrphanedAppData);
        Assert.Equal(mock.At(@"Users\me\AppData\Local\GoneGame"), orphan.Path, ignoreCase: true);
    }

    [Fact]
    public async Task Large_old_unused_and_protected_files_are_classified_for_review()
    {
        using var mock = new MockSystem();
        mock.CreateFile(@"Data\big.bin", new string('x', 4 * 1024 * 1024));
        mock.CreateFile(@"Users\me\Documents\big-doc.bin", new string('z', 4 * 1024 * 1024));
        Old(mock.CreateFile(@"Users\me\Downloads\setup.exe", new string('x', 1000)), 45);
        Old(mock.CreateFile(@"Users\me\Downloads\photo.jpg", new string('x', 1000)), 45);
        Old(mock.CreateFile(@"Users\me\Downloads\recent.zip", new string('x', 1000)), 5);
        Old(mock.CreateFile(@"Data\old.bin", new string('y', 1536 * 1024)), 200);
        mock.CreateFile(@"Tools\NSFCleaner.exe", new string('x', 4 * 1024 * 1024));
        mock.CreateFile(@"Users\me\AppData\Local\Docker\disk.vhdx", new string('x', 4 * 1024 * 1024));

        var report = await AnalyzeAsync(mock, Settings(largeMb: 3, staleMb: 1));

        var big = Candidate(report, mock.At(@"Data\big.bin"));
        Assert.Equal((CleanupCategory.LargeFiles, RiskLevel.Review), (big.Category, big.Level));
        Assert.True(big.IsSelectable);
        Assert.False(big.IsPreselected);
        Assert.Equal(BuiltInExclusions.PersonalDocumentsId, Candidate(report, mock.At(@"Users\me\Documents\big-doc.bin")).Lock!.Rule.Id);
        Assert.Equal(CleanupCategory.OldDownloads, Candidate(report, mock.At(@"Users\me\Downloads\setup.exe")).Category);
        Assert.Equal(CleanupCategory.StaleFiles, Candidate(report, mock.At(@"Data\old.bin")).Category);

        var own = Candidate(report, mock.At(@"Tools\NSFCleaner.exe"));
        Assert.Equal(RiskLevel.Protected, own.Level);
        Assert.Equal(ProtectionReason.ApplicationData, own.Protection);
        Assert.False(own.IsSelectable);

        Assert.DoesNotContain(report.Candidates, c => c.Path.EndsWith("photo.jpg") || c.Path.EndsWith("recent.zip") || c.Path.EndsWith("disk.vhdx"));
    }

    [Fact]
    public async Task Items_whose_names_end_in_a_dot_or_space_are_never_offered()
    {
        using var mock = new MockSystem();
        var odd = mock.At(@"Users\me\Downloads\setup.exe ");
        Old(mock.CreateFile(@"Users\me\Downloads\setup.exe", new string('x', 1000)), 45);
        File.WriteAllBytes(@"\\?\" + odd, new byte[1000]);
        FileAge.Set(@"\\?\" + odd, 45, Now);
        try
        {
            var report = await AnalyzeAsync(mock);

            var downloads = report.Candidates.Where(c => c.Category == CleanupCategory.OldDownloads).ToList();
            Assert.Equal(mock.At(@"Users\me\Downloads\setup.exe"), Assert.Single(downloads).Path, ignoreCase: true);
        }
        finally
        {
            File.Delete(@"\\?\" + odd);
        }
    }

    [Fact]
    public async Task Duplicates_need_identical_content_ignore_hard_links_and_keep_the_oldest_copy()
    {
        using var mock = new MockSystem();
        var content = new byte[200 * 1024];
        new Random(42).NextBytes(content);
        var a = Write(mock.At(@"Data\dup\a.bin"), content, ageDays: 300);
        var b = Write(mock.At(@"Data\dup\b.bin"), content, ageDays: 10);
        var c = Write(mock.At(@"Data\other\c.bin"), content, ageDays: 20);
        HardLink.Create(mock.At(@"Data\dup\a-link.bin"), a);
        var near = (byte[])content.Clone();
        near[^1] ^= 0xFF; // same size and same first 64 KB, different end
        Write(mock.At(@"Data\near.bin"), near, ageDays: 5);
        Write(mock.At(@"Users\me\AppData\Local\App\copy.bin"), content, ageDays: 5);
        mock.CreateFile(@"Projects\Game\Assets\Player.cs.meta", "meta");
        mock.CreateFile(@"Projects\Game\ProjectSettings\ProjectVersion.txt", "6000");
        Write(mock.At(@"Projects\Game\Library\PackageCache\copy.bin"), content, ageDays: 5);  // Unity cache of an active project
        Write(mock.At(@"Games\Launcher\Instances\Pack\saves\World\copy.bin"), content, ageDays: 5); // game save
        mock.CreateFile(@"Games\Tool\tool.exe", "exe");
        mock.CreateFile(@"Games\Tool\tool.dll", "dll");
        Write(mock.At(@"Games\Tool\data\copy.bin"), content, ageDays: 5); // program data
        File.SetLastAccessTimeUtc(b, Now.AddDays(-100));
        var accessBefore = File.GetLastAccessTimeUtc(b);

        var report = await AnalyzeAsync(mock, Settings(largeMb: 100, staleMb: 100, duplicateKb: 64));

        var group = Assert.Single(report.DuplicateGroups);
        Assert.Equal(200 * 1024, group.Size);
        Assert.Equal(3, group.Files.Count);
        Assert.Contains(group.Files, f => f.Path.Equals(b, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(group.Files, f => f.Path.Equals(c, StringComparison.OrdinalIgnoreCase));
        var keeper = Assert.Single(group.Files, f => f.IsSuggestedKeeper);
        Assert.StartsWith(mock.At(@"Data\dup\a"), keeper.Path, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2 * 200 * 1024, group.WastedBytes);

        var duplicates = report.Candidates.Where(x => x.Category == CleanupCategory.Duplicates).ToList();
        Assert.Equal([b, c], duplicates.Select(x => x.Path).Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        Assert.All(duplicates, d => Assert.Equal(group.Id, d.DuplicateGroupId));
        Assert.Equal(accessBefore, File.GetLastAccessTimeUtc(b)); // reading did not count as use
    }

    [Fact]
    public async Task Leftover_app_data_of_uninstalled_software_is_listed_for_review()
    {
        using var mock = new MockSystem();
        var twoMb = new string('x', 2 * 1024 * 1024);
        Old(mock.CreateFile(@"Users\me\AppData\Local\OldGame\data.pak", twoMb), 200);
        Old(mock.CreateFile(@"Users\me\AppData\Local\OldGame\logs\x.log", "log"), 200);
        Old(mock.CreateFile(@"Users\me\AppData\Local\KnownApp\data.bin", twoMb), 200);
        Old(mock.CreateFile(@"Users\me\AppData\Roaming\Vendor\settings.bin", twoMb), 200);
        Old(mock.CreateFile(@"Users\me\AppData\Local\PortableTool\tool.exe", twoMb), 200);
        Old(mock.CreateFile(@"Users\me\AppData\Local\Tiny\a.bin", "tiny"), 200);
        Old(mock.CreateFile(@"Users\me\AppData\Local\RecentApp\a.bin", twoMb), 2);
        Old(mock.CreateFile(@"Users\me\AppData\LocalLow\OldUnityGame\save.dat", twoMb), 200);

        var report = await AnalyzeAsync(mock, software: new FakeSoftwareCatalog("Known App", "Vendor Inc."));

        var orphans = report.Candidates.Where(c => c.Category == CleanupCategory.OrphanedAppData).ToList();
        Assert.Equal(
            new[] { @"Users\me\AppData\Local\OldGame", @"Users\me\AppData\LocalLow\OldUnityGame" }.Select(mock.At).Order(StringComparer.OrdinalIgnoreCase),
            orphans.Select(c => c.Path).Order(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
        Assert.All(orphans, o => Assert.Equal(RiskLevel.Review, o.Level));
        Assert.True(orphans.Single(o => o.Path.EndsWith("OldUnityGame")).IsLocked); // LocalLow keeps game saves locked

        // The old log inside the leftover folder is covered by it, not listed twice.
        Assert.DoesNotContain(report.Candidates, c => c.RuleId == "logs");
    }

    [Fact]
    public async Task Broken_shortcuts_are_found_where_shortcuts_live()
    {
        using var mock = new MockSystem();
        var existing = mock.CreateFile(@"Data\exists.txt", "x");
        ShortcutFile.Create(mock.At(@"Users\me\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Gone.lnk"), mock.At(@"Data\gone.exe"));
        ShortcutFile.Create(mock.At(@"Users\me\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Fine.lnk"), existing);
        ShortcutFile.Create(mock.At(@"Users\me\Desktop\Gone too.lnk"), mock.At(@"Data\gone.txt"));
        ShortcutFile.Create(mock.At(@"Data\Elsewhere.lnk"), mock.At(@"Data\gone.txt"));
        ShortcutFile.Create(mock.At(@"Users\me\Desktop\Usb.lnk"), @"E:\missing.txt", driveType: 2);

        var report = await AnalyzeAsync(mock);

        var broken = report.Candidates.Where(c => c.Category == CleanupCategory.BrokenShortcuts).ToList();
        Assert.Equal(
            new[] { @"Users\me\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Gone.lnk", @"Users\me\Desktop\Gone too.lnk" }
                .Select(mock.At).Order(StringComparer.OrdinalIgnoreCase),
            broken.Select(c => c.Path).Order(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
        Assert.True(broken.Single(c => c.Path.Contains("Start Menu")).IsPreselected);
        Assert.True(broken.Single(c => c.Path.Contains("Desktop")).IsLocked); // personal folder until the user unlocks it
    }

    [Fact]
    public async Task Recycle_bins_of_scanned_volumes_are_listed_through_the_shell()
    {
        using var mock = new MockSystem();
        var recycleBin = new FakeRecycleBin((12_345, 3));

        var report = await AnalyzeAsync(mock, recycleBin: recycleBin);

        var bin = Assert.Single(report.Candidates, c => c.Kind == CandidateKind.RecycleBin);
        Assert.Equal(Path.GetPathRoot(mock.RootPath), bin.Path, ignoreCase: true);
        Assert.Equal(12_345, bin.Size);
        Assert.True(bin.IsPreselected);
        Assert.Single(recycleBin.Queried);
    }

    [Fact]
    public async Task Folder_scans_do_not_offer_the_drive_Recycle_Bin()
    {
        using var mock = new MockSystem();
        var recycleBin = new FakeRecycleBin((12_345, 3));

        var report = await AnalyzeAsync(mock, recycleBin: recycleBin, offerRecycleBins: false);

        Assert.DoesNotContain(report.Candidates, c => c.Kind == CandidateKind.RecycleBin);
        Assert.Empty(recycleBin.Queried);
    }

    [Fact]
    public async Task A_folder_scan_inside_a_rule_folder_offers_only_the_scanned_part()
    {
        using var mock = new MockSystem();
        Old(mock.CreateFile(@"Users\me\AppData\Local\Temp\sub\old.tmp", "scanned"), 3);
        Old(mock.CreateFile(@"Users\me\AppData\Local\Temp\elsewhere\old.tmp", "not scanned"), 3);
        Old(mock.CreateFile(@"Users\me\AppData\Local\Temp\top.tmp", "not scanned"), 3);
        var root = mock.At(@"Users\me\AppData\Local\Temp\sub");

        var report = await AnalyzeAsync(mock, root: root);

        var temp = Single(report, "temp.user");
        Assert.Equal(root, temp.Path, ignoreCase: true);
        Assert.Equal(CandidateKind.FolderContents, temp.Kind);
        Assert.Equal(1, temp.FileCount);
        Assert.NotNull(temp.Filter); // still only files older than a day
    }

    [Fact]
    public async Task A_whole_folder_rule_is_narrowed_to_the_contents_of_the_scanned_root()
    {
        using var mock = new MockSystem();
        mock.CreateFile(@"Users\me\AppData\Local\npm-cache\_cacache\index-v5\a", "cache");
        mock.CreateFile(@"Users\me\AppData\Local\npm-cache\_logs\b.log", "log");
        var root = mock.At(@"Users\me\AppData\Local\npm-cache\_cacache");

        var report = await AnalyzeAsync(mock, root: root);

        var npm = Single(report, "pkg.npm");
        Assert.Equal(root, npm.Path, ignoreCase: true);
        Assert.Equal(CandidateKind.FolderContents, npm.Kind);
    }

    [Fact]
    public async Task Locked_candidates_carry_the_lock_that_the_user_may_lift_for_the_item()
    {
        using var mock = new MockSystem();
        var big = mock.CreateFile(@"Users\me\Documents\video.mp4", new string('x', 2 * 1024 * 1024));

        var report = await AnalyzeAsync(mock, Settings(largeMb: 1));

        var candidate = Candidate(report, big);
        Assert.True(candidate.IsLocked);
        Assert.Equal(BuiltInExclusions.PersonalDocumentsId, candidate.Lock!.Rule.Id);
        Assert.True(candidate.Lock.CanBeLiftedForItem);

        var lifted = CandidateLocks.FromSettings(Settings(largeMb: 1), mock.Paths, [new LockOverride(big, BuiltInExclusions.PersonalDocumentsId)]);
        Assert.Null(lifted.Find(candidate));
        Assert.True(lifted.IsLifted(candidate.Path, candidate.Kind));
    }

    [Fact]
    public async Task Skip_scanning_exclusions_flow_into_the_scan_and_hide_candidates()
    {
        using var mock = new MockSystem();
        Old(mock.CreateFile(@"Users\me\AppData\Local\Temp\old.tmp", "x"), 3);
        var settings = Settings() with
        {
            Exclusions = new ExclusionSettings
            {
                UserRules = [new ExclusionRule { Id = "u1", Kind = ExclusionKind.Folder, Value = mock.At(@"Users\me\AppData\Local\Temp"), Mode = ExclusionMode.SkipScan }],
            },
        };

        var report = await AnalyzeAsync(mock, settings);

        Assert.DoesNotContain(report.Candidates, c => c.Category == CleanupCategory.TempFiles);
    }

    [Fact]
    public async Task Duplicate_and_leftover_searches_can_be_left_out_of_the_scan()
    {
        using var mock = new MockSystem();
        var twoMb = new string('x', 2 * 1024 * 1024);
        Old(mock.CreateFile(@"Users\me\AppData\Local\GoneGame\save.dat", twoMb), 200);
        mock.CreateFile(@"Data\a\copy.bin", new string('c', 4096));
        mock.CreateFile(@"Data\b\copy.bin", new string('c', 4096));

        var full = await AnalyzeAsync(mock, Settings(duplicateKb: 1));
        Assert.Single(full.DuplicateGroups);
        Assert.Contains(full.Candidates, c => c.Category == CleanupCategory.OrphanedAppData);

        var narrow = await AnalyzeAsync(mock, Settings(duplicateKb: 1) with
        {
            Scan = new ScanSettings { DuplicateMinSizeKb = 1, FindDuplicates = false, FindOrphanedAppData = false },
        });

        Assert.Empty(narrow.DuplicateGroups);
        Assert.DoesNotContain(narrow.Candidates, c => c.Category is CleanupCategory.Duplicates or CleanupCategory.OrphanedAppData);
    }

    private static async Task<CleanupReport> AnalyzeAsync(
        MockSystem mock,
        AppSettings? settings = null,
        IInstalledSoftwareCatalog? software = null,
        IRecycleBinInfo? recycleBin = null,
        string? root = null,
        bool offerRecycleBins = true)
    {
        var analyzer = new CleanupAnalyzer(
            mock.Paths,
            new ProtectionGuard(mock.Paths),
            software ?? new FakeSoftwareCatalog(),
            recycleBin ?? new FakeRecycleBin(),
            new FixedTimeProvider(Now),
            NullLogger<CleanupAnalyzer>.Instance);
        var analysis = analyzer.BeginAnalysis(settings ?? Settings(), offerRecycleBins);

        var engine = new ScanEngine(new DriveDetector(), mock.Paths, NullLogger<ScanEngine>.Instance);
        using var session = engine.Start(new ScanRequest { Roots = [root ?? mock.RootPath], Exclusions = analysis.Exclusions }, analysis, Ct);
        var scan = await session.Completion.WaitAsync(TimeSpan.FromSeconds(60), Ct);

        return await analysis.CompleteAsync(scan, cancellationToken: Ct);
    }

    private static AppSettings Settings(int largeMb = 500, int staleMb = 100, int duplicateKb = 1024) => new()
    {
        Scan = new ScanSettings { LargeFileThresholdMb = largeMb, StaleFileMinSizeMb = staleMb, DuplicateMinSizeKb = duplicateKb },
    };

    private static CleanupCandidate Single(CleanupReport report, string ruleId) =>
        Assert.Single(report.Candidates, c => c.RuleId == ruleId);

    private static CleanupCandidate Candidate(CleanupReport report, string path) =>
        Assert.Single(report.Candidates, c => c.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

    private static string Old(string path, double days) => FileAge.Set(path, days, Now);

    private static void Project(MockSystem mock, string folder, double ageDays, params string[] files)
    {
        foreach (var file in files)
        {
            Old(mock.CreateFile(Path.Combine(folder, file), file), ageDays);
        }
    }

    private static string Write(string path, byte[] content, double ageDays)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return Old(path, ageDays);
    }
}
