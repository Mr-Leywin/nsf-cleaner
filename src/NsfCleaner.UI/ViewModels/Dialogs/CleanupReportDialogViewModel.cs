using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Deletion;
using NsfCleaner.UI.Helpers;
using NsfCleaner.UI.Services;

namespace NsfCleaner.UI.ViewModels.Dialogs;

/// <summary>A headline number in a report.</summary>
public sealed record ReportTile(string Label, string Value, string Caption, DialogTone Tone)
{
    /// <summary>Read by screen readers for this list item.</summary>
    public override string ToString() => $"{Label}: {Value}";
}

/// <summary>One item of a cleanup or simulation, as listed in the report.</summary>
public sealed record CleanupResultRow(
    string Name,
    string Location,
    string OutcomeText,
    DialogTone Tone,
    string SizeText,
    string? Reason,
    CleanupOutcome Outcome)
{
    public bool HasReason => !string.IsNullOrEmpty(Reason);

    public bool IsProblem => Outcome is CleanupOutcome.Skipped or CleanupOutcome.Failed or CleanupOutcome.PartiallyCleaned;

    /// <summary>Read by screen readers for this list item.</summary>
    public override string ToString() => $"{Name}, {OutcomeText}, {SizeText}";
}

public enum ReportFilter
{
    All,
    Cleaned,
    Problems,
}

/// <summary>
/// The outcome of a simulation (what would happen, with a button to go ahead) or of a real
/// cleanup (what happened). Lists every item with the reason it was skipped or failed.
/// </summary>
public sealed partial class CleanupReportDialogViewModel : DialogViewModel
{
    private readonly IShellService? _shell;

    private CleanupReportDialogViewModel(IShellService? shell) => _shell = shell;

    public required string Subtitle { get; init; }

    public required IReadOnlyList<ReportTile> Tiles { get; init; }

    public required IReadOnlyList<CleanupResultRow> Rows { get; init; }

    public required string PrimaryText { get; init; }

    public string? SecondaryText { get; init; }

    public bool HasSecondary => SecondaryText is not null;

    public string? AuditLogPath { get; init; }

    public bool HasAuditLog => AuditLogPath is not null && _shell is not null;

    public bool IsPreview { get; init; }

    public string CleanedTabText => $"{(IsPreview ? "Temizlenecek" : "Temizlenen")} ({Format.Count(Rows.Count(r => !r.IsProblem))})";

    public string ProblemsTabText => $"Atlanan / hata ({Format.Count(Rows.Count(r => r.IsProblem))})";

    public string AllTabText => $"Tümü ({Format.Count(Rows.Count)})";

    public bool HasProblems => Rows.Any(r => r.IsProblem);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleRows))]
    public partial ReportFilter Filter { get; set; }

    public IReadOnlyList<CleanupResultRow> VisibleRows => Filter switch
    {
        ReportFilter.Cleaned => [.. Rows.Where(r => !r.IsProblem)],
        ReportFilter.Problems => [.. Rows.Where(r => r.IsProblem)],
        _ => Rows,
    };

    [RelayCommand]
    private void Primary() => Close(DialogChoice.Primary);

    [RelayCommand]
    private void Secondary() => Close(DialogChoice.Secondary);

    [RelayCommand]
    private void OpenAuditLog()
    {
        if (AuditLogPath is not null)
        {
            _shell?.ShowInExplorer(AuditLogPath);
        }
    }

    /// <summary>The report of a simulation: nothing was deleted.</summary>
    public static CleanupReportDialogViewModel ForPreview(CleanupResult result, IShellService? shell)
    {
        var would = result.Items.Where(i => i.Outcome == CleanupOutcome.WouldClean).ToList();
        var recycle = would.Where(i => i.Method == DeletionMethod.RecycleBin).Sum(i => i.Bytes);
        var permanent = would.Where(i => i.Method is DeletionMethod.Permanent or DeletionMethod.EmptyRecycleBin).Sum(i => i.Bytes);
        var problems = result.Items.Count(i => i.Outcome is CleanupOutcome.Skipped or CleanupOutcome.Failed);

        return new CleanupReportDialogViewModel(shell)
        {
            Title = "Simülasyon sonucu",
            Subtitle = "Hiçbir dosya silinmedi. Gerçek temizlikte olacaklar, her öğe şimdi yeniden denetlenerek hesaplandı.",
            Tone = DialogTone.Info,
            IsPreview = true,
            Tiles =
            [
                new("Temizlenecek", Format.Bytes(would.Sum(i => i.Bytes)), Format.Count(would.Count, "öğe"), DialogTone.Success),
                new("Geri Dönüşüm Kutusuna", Format.Bytes(recycle), "geri alınabilir", DialogTone.Info),
                new("Kalıcı silinecek", Format.Bytes(permanent), "geri alınamaz", permanent > 0 ? DialogTone.Danger : DialogTone.Info),
                new("Atlanacak", Format.Count(problems), "öğe (nedenleri listede)", problems > 0 ? DialogTone.Warning : DialogTone.Info),
            ],
            Rows = Order(result.Items.Select(i => Row(i, preview: true))),
            PrimaryText = "Şimdi temizle",
            SecondaryText = "Kapat",
            AuditLogPath = result.AuditLogPath,
        };
    }

    /// <summary>The report of a real cleanup.</summary>
    public static CleanupReportDialogViewModel ForResult(CleanupResult result, IShellService? shell)
    {
        var freed = result.Items.Where(i => i.Method is DeletionMethod.Permanent or DeletionMethod.EmptyRecycleBin).Sum(i => i.Bytes);
        var recycled = result.Items.Where(i => i.Method == DeletionMethod.RecycleBin).Sum(i => i.Bytes);
        var skipped = result.Items.Count(i => i.Outcome == CleanupOutcome.Skipped);
        // An item stopped half way was not a failure: the user asked for it.
        var failed = result.Items.Count(i => !i.Interrupted && i.Outcome is CleanupOutcome.Failed or CleanupOutcome.PartiallyCleaned);

        var subtitle = result.Cancelled
            ? "Temizlik durduruldu. Durdurulmadan önce işlenen öğeler aşağıda."
            : failed > 0
                ? "Temizlik tamamlandı; bazı öğeler silinemedi (çoğunlukla açık bir uygulama kullandığı için)."
                : "Temizlik tamamlandı.";

        return new CleanupReportDialogViewModel(shell)
        {
            Title = result.Cancelled ? "Temizlik durduruldu" : "Temizlik tamamlandı",
            Subtitle = subtitle,
            Tone = failed > 0 || result.Cancelled ? DialogTone.Warning : DialogTone.Success,
            Tiles =
            [
                new("Boşalan alan", Format.Bytes(freed), "kalıcı silindi", DialogTone.Success),
                new("Geri Dönüşüm Kutusunda", Format.Bytes(recycled), "kutu boşaltılınca alan açılır", DialogTone.Info),
                new("Atlanan", Format.Count(skipped), "öğe", skipped > 0 ? DialogTone.Warning : DialogTone.Info),
                new("Silinemeyen", Format.Count(failed), "öğe", failed > 0 ? DialogTone.Danger : DialogTone.Info),
            ],
            Rows = Order(result.Items.Select(i => Row(i, preview: false))),
            PrimaryText = "Tamam",
            AuditLogPath = result.AuditLogPath,
        };
    }

    /// <summary>What happened to an item (or would happen, in a simulation), in Turkish, with its tone.</summary>
    internal static (string Text, DialogTone Tone) Describe(CleanupOutcome outcome, DeletionMethod method, bool preview) => (outcome, method) switch
    {
        (CleanupOutcome.Recycled, _) => ("Geri Dönüşüm Kutusuna taşındı", DialogTone.Success),
        (CleanupOutcome.Deleted, DeletionMethod.EmptyRecycleBin) => ("Boşaltıldı", DialogTone.Success),
        (CleanupOutcome.Deleted, _) => ("Kalıcı olarak silindi", DialogTone.Success),
        (CleanupOutcome.PartiallyCleaned, _) => ("Kısmen temizlendi", DialogTone.Warning),
        (CleanupOutcome.WouldClean, DeletionMethod.RecycleBin) => ("Geri Dönüşüm Kutusuna taşınacak", DialogTone.Info),
        (CleanupOutcome.WouldClean, DeletionMethod.EmptyRecycleBin) => ("Boşaltılacak (kalıcı)", DialogTone.Danger),
        (CleanupOutcome.WouldClean, _) => ("Kalıcı olarak silinecek", DialogTone.Danger),
        (CleanupOutcome.Skipped, _) => (preview ? "Atlanacak" : "Atlandı", DialogTone.Warning),
        _ => (preview ? "Temizlenemeyecek" : "Silinemedi", DialogTone.Danger),
    };

    internal static List<CleanupResultRow> Order(IEnumerable<CleanupResultRow> rows) =>
        [.. rows.OrderByDescending(r => r.Outcome is CleanupOutcome.Failed or CleanupOutcome.PartiallyCleaned)
            .ThenByDescending(r => r.Outcome == CleanupOutcome.Skipped)];

    private static CleanupResultRow Row(CleanupItemResult item, bool preview)
    {
        var candidate = item.Candidate;
        var (text, tone) = item.Interrupted
            ? (item.Outcome == CleanupOutcome.PartiallyCleaned ? "Durduruldu · kısmen temizlendi" : "Durduruldu", DialogTone.Warning)
            : Describe(item.Outcome, item.Method, preview);

        var reason = item.Reason;
        if (item.Failures.Count > 1)
        {
            reason = $"{reason} ({Format.Count(item.Failures.Count)} dosya)";
        }

        // Files by name; folders and caches by what they are ("Chrome önbelleği"), with the path below.
        var isFile = candidate.Kind == CandidateKind.File;
        var name = isFile ? Path.GetFileName(candidate.Path) : candidate.Title;
        return new CleanupResultRow(
            string.IsNullOrEmpty(name) ? candidate.Path : name,
            isFile ? Path.GetDirectoryName(candidate.Path) ?? candidate.Path : candidate.Path,
            text,
            tone,
            Format.Bytes(item.Outcome is CleanupOutcome.Skipped or CleanupOutcome.Failed ? candidate.Size : item.Bytes),
            reason,
            item.Outcome);
    }
}
