namespace DiscCleaner.UI.ViewModels;

public sealed class ResultsViewModel : PageViewModel
{
    public override string Title => "Sonuçlar";

    public override string Description => "Bulunan dosyaları risk seviyesine göre incele, seç ve güvenle temizle.";

    public override string IconGlyph => "";

    public override string? UnderConstructionNote => "Sonuç tablosu, filtreler ve temizleme çubuğu Faz 5'te eklenecek.";
}
