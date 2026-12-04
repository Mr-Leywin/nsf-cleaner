using NsfCleaner.Core.Config;

namespace NsfCleaner.Tests.Config;

public sealed class AppearanceSettingsTests
{
    [Fact]
    public void Default_theme_is_nightshift_dark()
    {
        Assert.Equal("nightshift-dark", AppSettings.Default.Appearance.ThemeId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_theme_id_falls_back_to_the_default_and_is_reported(string themeId)
    {
        var input = AppSettings.Default with { Appearance = new AppearanceSettings { ThemeId = themeId } };

        var (settings, issues) = SettingsValidator.Normalize(input);

        Assert.Equal(AppearanceSettings.DefaultThemeId, settings.Appearance.ThemeId);
        Assert.Contains(issues, issue => issue.StartsWith("appearance.themeId", StringComparison.Ordinal));
    }

    [Fact]
    public void Theme_id_is_trimmed_and_system_is_kept()
    {
        var input = AppSettings.Default with { Appearance = new AppearanceSettings { ThemeId = "  system " } };

        var (settings, issues) = SettingsValidator.Normalize(input);

        Assert.Equal(AppearanceSettings.SystemThemeId, settings.Appearance.ThemeId);
        Assert.Empty(issues);
    }

    [Fact]
    public void Settings_file_without_an_appearance_section_still_loads_with_the_default_theme()
    {
        using var temp = new NsfCleaner.Tests.TestSupport.TempDirectory();
        var paths = new AppPaths(temp.Combine("data"));
        Directory.CreateDirectory(paths.RootDirectory);
        File.WriteAllText(paths.SettingsFile, """{ "schemaVersion": 1, "scan": { "largeFileThresholdMb": 750 } }""");
        var store = new SettingsStore(paths, Microsoft.Extensions.Logging.Abstractions.NullLogger<SettingsStore>.Instance);

        var result = store.Load();

        Assert.Equal(750, result.Settings.Scan.LargeFileThresholdMb);
        Assert.Equal(AppearanceSettings.DefaultThemeId, result.Settings.Appearance.ThemeId);
    }

    [Fact]
    public void A_custom_theme_is_cleaned_up_and_kept_even_when_another_theme_is_selected()
    {
        var input = AppSettings.Default with
        {
            Appearance = new AppearanceSettings
            {
                ThemeId = "dracula",
                Custom = new CustomThemeSettings
                {
                    Mode = "purple",
                    Tokens = new Dictionary<string, string>
                    {
                        ["--primary"] = "#FF7899",
                        ["--ring"] = "#12345680",
                        ["--card"] = "red",
                        ["background"] = "#000000",
                    },
                },
            },
        };

        var (settings, issues) = SettingsValidator.Normalize(input);

        Assert.Equal("dracula", settings.Appearance.ThemeId);
        var custom = settings.Appearance.Custom!;
        Assert.Equal(CustomThemeSettings.Dark, custom.Mode);
        Assert.Equal(new[] { "--primary", "--ring" }, custom.Tokens.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal("#ff7899", custom.Tokens["--primary"]);
        Assert.Equal(3, issues.Count);
    }

    [Fact]
    public void Selecting_the_custom_theme_without_having_one_falls_back_to_the_default()
    {
        var input = AppSettings.Default with { Appearance = new AppearanceSettings { ThemeId = AppearanceSettings.CustomThemeId } };

        var (settings, issues) = SettingsValidator.Normalize(input);

        Assert.Equal(AppearanceSettings.DefaultThemeId, settings.Appearance.ThemeId);
        Assert.Single(issues);
    }

    [Fact]
    public void A_custom_theme_survives_saving_and_loading()
    {
        using var temp = new NsfCleaner.Tests.TestSupport.TempDirectory();
        var paths = new AppPaths(temp.Combine("data"));
        var store = new SettingsStore(paths, Microsoft.Extensions.Logging.Abstractions.NullLogger<SettingsStore>.Instance);
        var settings = AppSettings.Default with
        {
            Appearance = new AppearanceSettings
            {
                ThemeId = AppearanceSettings.CustomThemeId,
                Custom = new CustomThemeSettings { Mode = "light", Tokens = new Dictionary<string, string> { ["--primary"] = "#ff7899", ["--border"] = "#00000020" } },
            },
        };

        store.Save(settings);
        var loaded = store.Load().Settings.Appearance;

        Assert.Equal(AppearanceSettings.CustomThemeId, loaded.ThemeId);
        Assert.Equal("light", loaded.Custom!.Mode);
        Assert.Equal("#00000020", loaded.Custom.Tokens["--border"]);
    }

    [Fact]
    public void A_settings_file_written_when_the_radius_was_adjustable_still_loads()
    {
        using var temp = new NsfCleaner.Tests.TestSupport.TempDirectory();
        var paths = new AppPaths(temp.Combine("data"));
        Directory.CreateDirectory(paths.RootDirectory);
        File.WriteAllText(paths.SettingsFile, """{ "appearance": { "themeId": "custom", "custom": { "mode": "light", "radius": 6, "tokens": { "--primary": "#ff7899" } } } }""");
        var store = new SettingsStore(paths, Microsoft.Extensions.Logging.Abstractions.NullLogger<SettingsStore>.Instance);

        var loaded = store.Load().Settings.Appearance;

        Assert.Equal(AppearanceSettings.CustomThemeId, loaded.ThemeId);
        Assert.Equal("#ff7899", loaded.Custom!.Tokens["--primary"]);
    }
}
