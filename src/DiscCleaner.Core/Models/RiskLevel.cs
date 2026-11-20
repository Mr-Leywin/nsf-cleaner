namespace DiscCleaner.Core.Models;

/// <summary>
/// The four-tier necessity/risk classification. Numeric values are meaningful:
/// a higher value always means "riskier to delete".
/// </summary>
public enum RiskLevel
{
    /// <summary>Level 1 — definitely unnecessary, safe to bulk delete (green).</summary>
    Safe = 1,

    /// <summary>Level 2 — caches that are rebuilt automatically when needed (yellow).</summary>
    Regenerable = 2,

    /// <summary>Level 3 — needs the user's review; never pre-selected (orange).</summary>
    Review = 3,

    /// <summary>Level 4 — system/critical; can never be added to a deletion list (red).</summary>
    Protected = 4,
}
