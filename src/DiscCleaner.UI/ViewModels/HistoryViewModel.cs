namespace DiscCleaner.UI.ViewModels;

public sealed class HistoryViewModel : PageViewModel
{
    public override string Title => "Geçmiş";

    public override string Description => "Önceki temizlik oturumları: silinen dosyalar, silme modu ve kazanılan alan.";

    public override string IconGlyph => "";

    public override string? UnderConstructionNote => "Temizlik geçmişi Faz 6'da eklenecek.";
}
