using NsfCleaner.Core.Models;

namespace NsfCleaner.UI.ViewModels;

/// <summary>User-facing name and explanation of a <see cref="RiskLevel"/>.</summary>
public sealed record RiskLevelInfo(RiskLevel Level, string Badge, string Title, string Description)
{
    /// <summary>Read by screen readers for this list item.</summary>
    public override string ToString() => $"{Badge} {Title}";

    public static IReadOnlyList<RiskLevelInfo> All { get; } =
    [
        new(RiskLevel.Safe, "SEVİYE 1", "Güvenli",
            "Geçici dosyalar, güncelleme kalıntıları ve çökme dökümleri. Tek tıkla toplu temizlenebilir."),
        new(RiskLevel.Regenerable, "SEVİYE 2", "Önbellek",
            "Tarayıcı, GPU, oyun platformu ve geliştirme önbellekleri. Silinince ilk açılışta yeniden oluşturulur."),
        new(RiskLevel.Review, "SEVİYE 3", "İnceleme gerekli",
            "Büyük, eski, kopya veya yetim dosyalar. Varsayılan olarak seçili gelmez; tek tek incelersin."),
        new(RiskLevel.Protected, "SEVİYE 4", "Korumalı",
            "Sistem ve kritik dosyalar. Silme listesine hiçbir koşulda eklenemez."),
    ];
}
