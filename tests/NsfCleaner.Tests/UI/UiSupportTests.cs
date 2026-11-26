using System.Reflection;
using NsfCleaner.UI.Helpers;
using NsfCleaner.UI.Services;

namespace NsfCleaner.Tests.UI;

public class UiSupportTests
{
    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(512, "512 B")]
    [InlineData(1536, "1,5 KB")]
    [InlineData(3_317_862_400, "3,09 GB")]
    [InlineData(16_535_624_090, "15,4 GB")]
    [InlineData(210_453_397_504, "196 GB")]
    public void Sizes_are_shown_the_Turkish_way(long bytes, string expected) =>
        Assert.Equal(expected, Format.Bytes(bytes));

    [Theory]
    [InlineData(0.2, "bugün")]
    [InlineData(1.5, "dün")]
    [InlineData(5, "5 gün önce")]
    [InlineData(21, "3 hafta önce")]
    [InlineData(100, "3 ay önce")]
    [InlineData(800, "2 yıl önce")]
    public void Ages_read_naturally(double days, string expected)
    {
        var now = new DateTime(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(expected, Format.Age(now.AddDays(-days), now));
    }

    [Theory]
    [InlineData(@"C:\WINDOWS\Temp", "windows")]
    [InlineData(@"C:\Users\me\İndirilenler", "indirilenler")]
    [InlineData("ILIK", "ılık")]
    public void Search_ignores_case_including_Turkish_letters(string text, string query) =>
        Assert.True(Format.Contains(text, query));

    [Fact]
    public void List_items_read_out_as_words_not_as_type_names()
    {
        Assert.Equal("C: diskini analiz et", new NsfCleaner.UI.ViewModels.DriveChoice(@"C:\", "C: diskini analiz et").ToString());
        Assert.Equal("Kişisel klasörler", new NsfCleaner.UI.ViewModels.Exclusions.RuleGroupHeader("Kişisel klasörler", "x").ToString());
        Assert.Equal("Boşalan alan: 3 GB", new NsfCleaner.UI.ViewModels.Dialogs.ReportTile("Boşalan alan", "3 GB", "", default).ToString());
        Assert.Equal("SEVİYE 1 Güvenli", NsfCleaner.UI.ViewModels.RiskLevelInfo.All[0].ToString());
    }

    [Fact]
    public void The_exe_carries_the_product_name_and_the_license_holder()
    {
        var assembly = typeof(NsfCleaner.UI.MainWindow).Assembly;

        Assert.Equal("NSFCleaner", assembly.GetName().Name);
        Assert.Equal("NSF Cleaner", assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product);
        Assert.Equal("NSF Cleaner", assembly.GetCustomAttribute<AssemblyTitleAttribute>()?.Title);
        Assert.Equal("Copyright (c) 2026 Osman Barış MEDİNE (Mr Leywin)", assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright);
        Assert.StartsWith("1.0.0", assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);
    }

    [Fact]
    public void Running_programs_are_matched_to_the_caches_being_cleaned()
    {
        var detector = new RunningAppsDetector(name => name is "chrome" or "Discord" or "Code");

        Assert.Equal(["Google Chrome", "Discord", "Visual Studio Code"], detector.FindRunning().Select(a => a.Name));
        Assert.Equal(["Discord"], detector.FindRunning(["app.discord", "temp.user"]).Select(a => a.Name));
        Assert.Empty(detector.FindRunning(["pkg.npm"]));
    }
}
