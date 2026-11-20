namespace DiscCleaner.UI.ViewModels;

public sealed class ExclusionsViewModel : PageViewModel
{
    public override string Title => "İstisnalar";

    public override string Description => "Taranmasını veya silinmesini istemediğin klasörleri, dosyaları ve uzantıları yönet.";

    public override string IconGlyph => "";

    public override string? UnderConstructionNote => "İstisna düzenleyicisi (klasör seçme, sürükle-bırak) Faz 6'da eklenecek.";
}
