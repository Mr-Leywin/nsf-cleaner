namespace DiscCleaner.UI.ViewModels;

public sealed class DiskAnalysisViewModel : PageViewModel
{
    public override string Title => "Disk Analizi";

    public override string Description => "Seçili diskte hangi klasörün ne kadar yer kapladığını büyükten küçüğe gör.";

    public override string IconGlyph => "";

    public override string? UnderConstructionNote => "Klasör boyut ağacı Faz 6'da eklenecek.";
}
