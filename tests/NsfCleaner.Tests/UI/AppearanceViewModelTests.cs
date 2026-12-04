using System.Windows;
using System.Windows.Media;
using Nightshift.Design.Wpf;
using NsfCleaner.Core.Config;
using NsfCleaner.Tests.TestSupport;
using NsfCleaner.UI.ViewModels;

namespace NsfCleaner.Tests.UI;

/// <summary>The Görünüm page: theme cards, the color editor, saving and the live preview. Runs on the WPF test thread (the theme lives in application resources).</summary>
public class AppearanceViewModelTests
{
    private static Task Run(Action<UiHarness, AppearanceViewModel> test) => WpfHost.RunAsync(() =>
    {
        using var ui = new UiHarness();
        // Start from a known theme, as the app does at startup.
        NsThemeManager.Apply("nightshift-dark");
        test(ui, ui.Get<AppearanceViewModel>());
        return Task.CompletedTask;
    });

    private static void WaitUntil(Func<bool> done)
    {
        for (var i = 0; i < 40 && !done(); i++)
        {
            Thread.Sleep(20);
            WpfHost.DoEvents();
        }
    }

    private static Color Primary => (Color)Application.Current.FindResource("Ns.Color.Primary");

    private static TokenRowViewModel Row(AppearanceViewModel page, string token) =>
        page.Groups.SelectMany(g => g.Rows).Single(r => r.Name == token);

    [Fact]
    public Task Every_ready_made_theme_has_a_card_and_the_current_one_is_marked() => Run((ui, page) =>
    {
        var tiles = page.Sections.SelectMany(s => s.Tiles).ToList();
        Assert.Contains(tiles, t => t.Id == "system" && t.SplitTheme is not null);
        Assert.Contains(tiles, t => t.Id == "system:classic");
        foreach (var theme in NsThemes.All)
        {
            Assert.Single(tiles, t => t.Id == theme.Id);
        }

        Assert.Equal("nightshift-dark", Assert.Single(tiles, t => t.IsSelected).Id);
        Assert.False(page.HasCustom);
        Assert.Equal(36, page.Groups.Sum(g => g.Rows.Count));
        Assert.All(page.Groups.SelectMany(g => g.Rows), r => Assert.False(string.IsNullOrWhiteSpace(r.Description)));
    });

    [Fact]
    public Task Changing_the_theme_does_not_wake_the_rest_of_the_app() => Run((ui, page) =>
    {
        // Every other page listens to Changed (the results list re-checks every item against the exclusions on it),
        // so a theme change, which is frequent and must feel instant, only raises AppearanceChanged.
        var changed = 0;
        var appearance = 0;
        ui.Settings.Changed += (_, _) => changed++;
        ui.Settings.AppearanceChanged += (_, _) => appearance++;

        page.SelectThemeCommand.Execute("dracula");
        Assert.Equal((0, 1), (changed, appearance));

        page.IsLightMode = true; // custom theme edits are appearance too
        page.FlushPendingSave();
        Assert.Equal(0, changed);

        ui.Settings.Update(s => s with { Scan = s.Scan with { FindDuplicates = !s.Scan.FindDuplicates } });
        Assert.Equal(1, changed);
    });

    [Fact]
    public Task Clicking_through_many_cards_quickly_draws_only_the_newest_theme() => Run((ui, page) =>
    {
        // Each theme change repaints the whole window; applying every one of a burst of clicks froze the UI.
        ui.Get<NsfCleaner.UI.Services.ThemeService>().Start();
        var applied = 0;
        void Count(NsTheme _) => applied++;
        NsThemeManager.ThemeChanged += Count;
        try
        {
            WpfHost.DoEvents();
            applied = 0;
            var ids = new[] { "sakura-light", "dracula", "nightshift-light", "terra-dark", "contrast-light" };
            for (var i = 0; i < 30; i++)
            {
                page.SelectThemeCommand.Execute(ids[i % ids.Length]);
            }

            for (var i = 0; i < 20 && NsThemeManager.Current?.Id != "contrast-light"; i++)
            {
                Thread.Sleep(50);
                WpfHost.DoEvents();
            }

            Assert.Equal("contrast-light", NsThemeManager.Current?.Id); // the last one wins
            Assert.Equal("contrast-light", ui.Settings.Current.Appearance.ThemeId);
            Assert.InRange(applied, 1, 3); // not 30
        }
        finally
        {
            NsThemeManager.ThemeChanged -= Count;
        }
    });

    [Fact]
    public Task Picking_a_card_saves_the_theme_and_moves_the_mark() => Run((ui, page) =>
    {
        page.SelectThemeCommand.Execute("sakura-light");
        Assert.Equal("sakura-light", ui.Settings.Current.Appearance.ThemeId);
        Assert.Equal("sakura-light", Assert.Single(page.Sections.SelectMany(s => s.Tiles), t => t.IsSelected).Id);

        page.SelectThemeCommand.Execute("system:classic");
        Assert.Equal("system:classic", ui.Settings.Current.Appearance.ThemeId);

        page.SelectThemeCommand.Execute("custom"); // there is no custom theme yet
        Assert.Equal("system:classic", ui.Settings.Current.Appearance.ThemeId);
    });

    [Fact]
    public Task Editing_a_color_applies_at_once_and_is_saved_as_the_custom_theme() => Run((ui, page) =>
    {
        var before = Primary;
        Row(page, "--primary").Text = "255,120,153"; // any notation is accepted
        WaitUntil(() => Primary != before); // drawn right after the input already waiting (never later than a fraction of a second)

        Assert.NotEqual(before, Primary);
        Assert.Equal(Color.FromRgb(255, 120, 153), Primary);
        Assert.Equal("#ff7899", Row(page, "--primary").Value);
        Assert.True(page.HasCustom);
        Assert.Equal("custom", Assert.Single(page.Sections.SelectMany(s => s.Tiles).Append(page.CustomTile!), t => t.IsSelected).Id);

        page.FlushPendingSave();
        var saved = ui.Settings.Current.Appearance;
        Assert.Equal("custom", saved.ThemeId);
        Assert.Equal("#ff7899", saved.Custom!.Tokens["--primary"]);
        Assert.Equal(36, saved.Custom.Tokens.Count);
        Assert.Equal(CustomThemeSettings.Dark, saved.Custom.Mode);
        Assert.Equal(Color.FromRgb(255, 120, 153), Primary); // saving does not change what is shown
    });

    [Fact]
    public Task Text_that_is_not_a_color_changes_nothing_and_is_marked() => Run((ui, page) =>
    {
        var row = Row(page, "--primary");
        var before = row.Value;

        row.Text = "zzz";
        Assert.True(row.IsInvalid);
        Assert.Equal(before, row.Value);
        Assert.False(page.HasCustom);

        row.RevertText();
        Assert.False(row.IsInvalid);
        Assert.Equal(before, row.Text);
    });

    [Fact]
    public Task Mode_belongs_to_the_custom_theme_and_the_corner_radius_never_changes() => Run((ui, page) =>
    {
        page.IsLightMode = true;
        page.FlushPendingSave();

        var custom = ui.Settings.Current.Appearance.Custom!;
        Assert.Equal(CustomThemeSettings.Light, custom.Mode);
        Assert.False(page.IsDarkMode);
        Assert.Equal(new CornerRadius(12), Application.Current.FindResource("Ns.CornerRadius"));
        NsThemeManager.Apply("dracula");
        Assert.Equal(new CornerRadius(12), Application.Current.FindResource("Ns.CornerRadius"));
    });

    [Fact]
    public Task Starting_from_a_ready_made_theme_copies_it_and_the_custom_theme_can_be_deleted() => Run((ui, page) =>
    {
        page.StartId = "dracula";
        page.CopyFromThemeCommand.Execute(null);
        page.FlushPendingSave();

        var custom = ui.Settings.Current.Appearance.Custom!;
        Assert.Equal(NsThemes.TokensOf(NsThemeManager.Find("dracula")!)["--primary"], custom.Tokens["--primary"]);
        Assert.Equal("custom", ui.Settings.Current.Appearance.ThemeId);

        page.DeleteCustomCommand.Execute(null);
        Assert.Null(ui.Settings.Current.Appearance.Custom);
        Assert.Equal(AppearanceSettings.DefaultThemeId, ui.Settings.Current.Appearance.ThemeId);
        Assert.False(page.HasCustom);
        Assert.Equal(NsThemes.TokensOf(NsThemeManager.Find("nightshift-dark")!)["--primary"], Row(page, "--primary").Value);
    });

    [Fact]
    public Task A_theme_made_in_the_web_editor_can_be_imported_and_junk_is_refused() => Run((ui, page) =>
    {
        page.ImportText = "not json";
        page.ImportJsonCommand.Execute(null);
        Assert.True(page.ImportError);
        Assert.False(page.HasCustom);

        page.ImportText = """{ "mode": "light", "tokens": { "--primary": "#2563EB", "--background": "rgb(250 250 250)", "--card": "nonsense" } }""";
        page.ImportJsonCommand.Execute(null);
        Assert.False(page.ImportError);
        Assert.Equal("#2563eb", Row(page, "--primary").Value);
        Assert.Equal("#fafafa", Row(page, "--background").Value);
        Assert.Equal(NsThemes.TokensOf(NsThemeManager.Find("nightshift-dark")!)["--card"], Row(page, "--card").Value); // invalid: kept
        Assert.True(page.IsLightMode);
        Assert.Equal(string.Empty, page.ImportText);
    });

    [Fact]
    public Task Unreadable_color_pairs_are_reported() => Run((ui, page) =>
    {
        Assert.True(page.AuditOk);

        Row(page, "--foreground").Text = Row(page, "--background").Value; // text the same color as the page
        Assert.False(page.AuditOk);
        Assert.Contains(page.AuditFailures, f => f.StartsWith("Metin / Arka plan", StringComparison.Ordinal));
    });

    [Fact]
    public Task Leaving_the_page_saves_an_edit_that_is_still_waiting() => Run((ui, page) =>
    {
        Row(page, "--ring").Text = "#123456";
        Assert.Null(ui.Settings.Current.Appearance.Custom);

        page.OnNavigatedFrom();
        Assert.Equal("#123456", ui.Settings.Current.Appearance.Custom!.Tokens["--ring"]);
    });
}
