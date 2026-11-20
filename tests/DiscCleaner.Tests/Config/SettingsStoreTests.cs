using DiscCleaner.Core.Config;
using DiscCleaner.Core.Exclusions;
using DiscCleaner.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace DiscCleaner.Tests.Config;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly AppPaths _paths;
    private readonly SettingsStore _store;

    public SettingsStoreTests()
    {
        _paths = new AppPaths(_temp.Combine("data"));
        _store = new SettingsStore(_paths, NullLogger<SettingsStore>.Instance);
    }

    public void Dispose() => _temp.Dispose();

    private void WriteSettingsFile(string json)
    {
        Directory.CreateDirectory(_paths.RootDirectory);
        File.WriteAllText(_paths.SettingsFile, json);
    }

    [Fact]
    public void Missing_file_gives_defaults()
    {
        var result = _store.Load();

        Assert.Same(AppSettings.Default, result.Settings);
        Assert.Empty(result.Issues);
        Assert.False(result.WasReset);
    }

    [Fact]
    public void Saved_settings_load_back_unchanged()
    {
        var keepFolder = _temp.Combine("keep");
        var settings = AppSettings.Default with
        {
            Scan = new ScanSettings { LargeFileThresholdMb = 750, StaleFileAgeDays = 365 },
            Cleanup = new CleanupSettings { DefaultMode = DeleteMode.Permanent, DeleteCachesPermanently = true },
            Exclusions = new ExclusionSettings
            {
                UserRules =
                [
                    new ExclusionRule { Id = "user-1", Kind = ExclusionKind.Folder, Value = keepFolder, Mode = ExclusionMode.SkipScan, Label = "Arşiv" },
                    new ExclusionRule { Id = "user-2", Kind = ExclusionKind.Extension, Value = ".KRA" },
                ],
                BuiltInOverrides = new Dictionary<string, BuiltInExclusionOverride>
                {
                    [BuiltInExclusions.PersonalPicturesId] = new() { IsEnabled = false },
                },
            },
        };

        _store.Save(settings);
        var loaded = _store.Load().Settings;

        Assert.Equal(settings.Scan, loaded.Scan);
        Assert.Equal(settings.Cleanup, loaded.Cleanup);
        Assert.Collection(
            loaded.Exclusions.UserRules,
            rule => Assert.Equal(("user-1", ExclusionKind.Folder, keepFolder, ExclusionMode.SkipScan, "Arşiv"), (rule.Id, rule.Kind, rule.Value, rule.Mode, rule.Label)),
            rule => Assert.Equal(("user-2", ".kra"), (rule.Id, rule.Value)));
        Assert.False(loaded.Exclusions.BuiltInOverrides[BuiltInExclusions.PersonalPicturesId].IsEnabled);
    }

    [Fact]
    public void Corrupt_file_is_backed_up_and_defaults_are_used()
    {
        WriteSettingsFile("{ this is not json");

        var result = _store.Load();

        Assert.True(result.WasReset);
        Assert.Same(AppSettings.Default, result.Settings);
        Assert.False(File.Exists(_paths.SettingsFile));
        Assert.Equal("{ this is not json", File.ReadAllText(result.CorruptFileBackupPath!));
    }

    [Fact]
    public void Out_of_range_values_are_clamped()
    {
        WriteSettingsFile("""{ "scan": { "largeFileThresholdMb": -5, "oldLogAgeDays": 99999 } }""");

        var result = _store.Load();

        Assert.Equal(1, result.Settings.Scan.LargeFileThresholdMb);
        Assert.Equal(3650, result.Settings.Scan.OldLogAgeDays);
        Assert.Equal(2, result.Issues.Count);
    }

    [Fact]
    public void Invalid_user_rules_are_dropped_and_valid_ones_normalized()
    {
        var json = $$"""
            {
              "exclusions": {
                "userRules": [
                  { "id": "a", "kind": "folder", "value": "relative\\path" },
                  { "id": "b", "kind": "extension", "value": "*.PSD" },
                  { "id": "c", "kind": "gitRepositories" },
                  { "id": "builtin.fake", "kind": "folder", "value": "{{_temp.Path.Replace("\\", "\\\\")}}" }
                ],
                "builtInOverrides": { "not-a-builtin": { "isEnabled": false } }
              }
            }
            """;
        WriteSettingsFile(json);

        var result = _store.Load();
        var rules = result.Settings.Exclusions.UserRules;

        Assert.Equal(2, rules.Count);
        Assert.Equal(".psd", rules[0].Value);
        Assert.DoesNotContain(rules, r => r.Id.StartsWith(BuiltInExclusions.IdPrefix, StringComparison.Ordinal));
        Assert.Empty(result.Settings.Exclusions.BuiltInOverrides);
        Assert.Equal(3, result.Issues.Count);
    }

    [Fact]
    public void Comments_trailing_commas_and_unknown_properties_are_tolerated()
    {
        WriteSettingsFile("""
            {
              // edited by hand
              "futureFeature": { "enabled": true },
              "cleanup": { "defaultMode": "permanent", },
            }
            """);

        var result = _store.Load();

        Assert.False(result.WasReset);
        Assert.Equal(DeleteMode.Permanent, result.Settings.Cleanup.DefaultMode);
    }

    [Fact]
    public void Save_writes_readable_json_and_leaves_no_temporary_file()
    {
        _store.Save(AppSettings.Default);

        var json = File.ReadAllText(_paths.SettingsFile);
        Assert.Contains("\"defaultMode\": \"recycleBin\"", json);
        Assert.False(File.Exists(_paths.SettingsFile + ".tmp"));
    }
}
