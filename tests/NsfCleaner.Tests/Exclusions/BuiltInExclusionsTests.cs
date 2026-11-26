using NsfCleaner.Core.Config;
using NsfCleaner.Core.Exclusions;
using NsfCleaner.Tests.TestSupport;

namespace NsfCleaner.Tests.Exclusions;

public sealed class BuiltInExclusionsTests : IDisposable
{
    private readonly MockSystem _system = new();

    public void Dispose() => _system.Dispose();

    private ExclusionEvaluator CreateEvaluator(ExclusionSettings? settings = null)
    {
        var rules = (settings ?? new ExclusionSettings()).ComposeWith(BuiltInExclusions.Create(_system.Paths));
        return new ExclusionEvaluator(rules, new GitRepositoryLocator([_system.Paths.UserProfile]));
    }

    [Fact]
    public void Built_in_rules_are_resolved_from_system_paths_and_have_unique_ids()
    {
        var rules = BuiltInExclusions.Create(_system.Paths);

        Assert.All(rules, rule => Assert.True(rule.IsBuiltIn));
        Assert.Equal(rules.Count, rules.Select(r => r.Id).Distinct().Count());
        Assert.Contains(rules, r => r.Id == BuiltInExclusions.PersonalDocumentsId && r.Value == _system.Paths.Documents);
    }

    [Theory]
    // Personal folders, game saves and mods.
    [InlineData(@"Users\me\Documents\report.docx", true)]
    [InlineData(@"Users\me\Desktop\todo.txt", true)]
    [InlineData(@"Users\me\Saved Games\Game\save1.dat", true)]
    [InlineData(@"Users\me\Documents\My Games\Game\save1.dat", true)]
    [InlineData(@"Users\me\AppData\Roaming\.minecraft\saves\World1\level.dat", true)]
    [InlineData(@"Users\me\AppData\Roaming\.minecraft\mods\cool-mod.jar", true)]
    [InlineData(@"Users\me\AppData\Roaming\.minecraft\logs\latest.log", false)]
    [InlineData(@"Users\me\AppData\LocalLow\Studio\Game\save.json", true)]
    // GPU shader caches inside LocalLow stay cleanable (the rest of the NVIDIA folder does not).
    [InlineData(@"Users\me\AppData\LocalLow\NVIDIA\PerDriverVersion\DXCache\shader.bin", false)]
    [InlineData(@"Users\me\AppData\LocalLow\NVIDIA\PerDriverVersion\GLCache\abc\shader.bin", false)]
    [InlineData(@"Users\me\AppData\LocalLow\Intel\ShaderCache\x.bin", false)]
    [InlineData(@"Users\me\AppData\LocalLow\NVIDIA\settings.ini", true)]
    // Browser profile data is locked, browser caches are not.
    [InlineData(@"Users\me\AppData\Local\Google\Chrome\User Data\Default\Login Data", true)]
    [InlineData(@"Users\me\AppData\Local\Google\Chrome\User Data\Default\Bookmarks", true)]
    [InlineData(@"Users\me\AppData\Local\Google\Chrome\User Data\Default\Cache\Cache_Data\f_000001", false)]
    [InlineData(@"Users\me\AppData\Local\Microsoft\Edge\User Data\Profile 1\Code Cache\js\index", false)]
    [InlineData(@"Users\me\AppData\Roaming\Opera Software\Opera GX Stable\Login Data", true)]
    [InlineData(@"Users\me\AppData\Roaming\Opera Software\Opera GX Stable\GPUCache\data_1", false)]
    [InlineData(@"Users\me\AppData\Roaming\Mozilla\Firefox\Profiles\abc.default\logins.json", true)]
    [InlineData(@"Users\me\AppData\Local\Mozilla\Firefox\Profiles\abc.default\cache2\entries\x", false)]
    // Project and design files anywhere; ordinary downloads are not locked.
    [InlineData(@"Users\me\Downloads\poster.psd", true)]
    [InlineData(@"Users\me\Downloads\tool.py", true)]
    [InlineData(@"Users\me\Downloads\setup.exe", false)]
    [InlineData(@"Users\me\AppData\Local\Temp\setup-1\install.log", false)]
    public void Default_exclusions_protect_personal_and_profile_data(string relativePath, bool locked)
    {
        var evaluator = CreateEvaluator();

        Assert.Equal(locked, evaluator.GetDeletionLock(_system.At(relativePath), isDirectory: false) is not null);
    }

    [Fact]
    public void Default_exclusions_lock_git_sources_but_not_build_output()
    {
        _system.CreateFile(@"Users\me\Projects\app\.git\HEAD");
        var evaluator = CreateEvaluator();

        Assert.NotNull(evaluator.GetDeletionLock(_system.At(@"Users\me\Projects\app\src\main.ts"), isDirectory: false));
        Assert.Null(evaluator.GetDeletionLock(_system.At(@"Users\me\Projects\app\node_modules"), isDirectory: true));
        Assert.Null(evaluator.GetDeletionLock(_system.At(@"Users\me\Projects\app\obj\Debug"), isDirectory: true));
    }

    [Fact]
    public void Disabling_a_built_in_rule_lifts_only_that_rule()
    {
        var settings = new ExclusionSettings
        {
            BuiltInOverrides = new Dictionary<string, BuiltInExclusionOverride>
            {
                [BuiltInExclusions.PersonalDocumentsId] = new() { IsEnabled = false },
            },
        };

        var evaluator = CreateEvaluator(settings);

        Assert.Null(evaluator.GetDeletionLock(_system.At(@"Users\me\Documents\old-report.docx"), isDirectory: false));
        Assert.NotNull(evaluator.GetDeletionLock(_system.At(@"Users\me\Documents\My Games\Game\save.dat"), isDirectory: false));
        Assert.NotNull(evaluator.GetDeletionLock(_system.At(@"Users\me\Documents\design.psd"), isDirectory: false));
    }

    [Fact]
    public void A_built_in_rule_can_be_switched_to_skip_scanning()
    {
        var settings = new ExclusionSettings
        {
            BuiltInOverrides = new Dictionary<string, BuiltInExclusionOverride>
            {
                [BuiltInExclusions.PersonalVideosId] = new() { Mode = ExclusionMode.SkipScan },
            },
        };

        var evaluator = CreateEvaluator(settings);

        Assert.True(evaluator.ShouldSkipScanning(_system.Paths.Videos!, isDirectory: true));
        Assert.False(evaluator.ShouldSkipScanning(_system.Paths.Pictures!, isDirectory: true));
    }
}
