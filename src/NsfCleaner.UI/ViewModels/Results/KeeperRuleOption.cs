using NsfCleaner.Core.Cleanup;

namespace NsfCleaner.UI.ViewModels.Results;

/// <summary>An entry of the duplicates bar's rule list.</summary>
/// <param name="Title">As listed: "En yenisi kalsın".</param>
/// <param name="DoneText">For the message after applying: "37 grupta en yeni kopya kalacak".</param>
/// <param name="NeedsLocation">The rule needs a drive or folder.</param>
public sealed record KeeperRuleOption(KeeperRule Rule, string Title, string DoneText, bool NeedsLocation, string Hint)
{
    public static IReadOnlyList<KeeperRuleOption> All { get; } =
    [
        new(KeeperRule.Oldest, "En eskisi kalsın", "en eski kopya kalacak", false,
            "Her grupta ilk oluşturulan kopya kalır (taramanın önerisi); diğerleri seçilir."),
        new(KeeperRule.Newest, "En yenisi kalsın", "en yeni kopya kalacak", false,
            "Her grupta en son oluşturulan kopya kalır; diğerleri seçilir."),
        new(KeeperRule.ShortestPath, "En kısa yoldaki kalsın", "en üst klasördeki kopya kalacak", false,
            "Her grupta sürücü köküne en yakın (en az klasör içindeki) kopya kalır; diğerleri seçilir."),
        new(KeeperRule.DeepestPath, "En derin yoldaki kalsın", "en derindeki kopya kalacak", false,
            "Her grupta klasör ağacında en derindeki kopya kalır; diğerleri seçilir."),
        new(KeeperRule.KeepInLocation, "Şu konumdaki kalsın…", "seçtiğin konumdaki kopya kalacak", true,
            "Seçtiğin sürücüde ya da klasörde kopyası olan gruplarda oradaki kopya kalır; başka yerdekiler seçilir."),
        new(KeeperRule.DeleteInLocation, "Şu konumdakiler silinsin…", "seçtiğin konumdaki kopyalar silinecek", true,
            "Seçtiğin sürücüdeki ya da klasördeki kopyalar seçilir; başka yerdeki bir kopya kalır. Bütün kopyaları oradaysa grup değişmez."),
    ];

    /// <summary>Shown by the combo box and read by screen readers.</summary>
    public override string ToString() => Title;
}
