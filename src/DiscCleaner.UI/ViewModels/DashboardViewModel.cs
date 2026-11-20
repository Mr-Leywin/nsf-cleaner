namespace DiscCleaner.UI.ViewModels;

public sealed class DashboardViewModel : PageViewModel
{
    public override string Title => "Ana Ekran";

    public override string Description => "Disklerinin doluluk durumu, son tarama özeti ve hızlı işlemler.";

    public override string IconGlyph => "";

    public override string? UnderConstructionNote => "Disk kartları ve hızlı tarama işlemleri Faz 5'te eklenecek.";

    public IReadOnlyList<RiskLevelInfo> RiskLevels { get; } = RiskLevelInfo.All;
}
