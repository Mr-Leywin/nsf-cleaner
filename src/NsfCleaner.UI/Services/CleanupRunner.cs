using CommunityToolkit.Mvvm.ComponentModel;
using NsfCleaner.Core.Cleanup;
using NsfCleaner.Core.Config;
using NsfCleaner.Core.Deletion;
using NsfCleaner.Core.Models;
using NsfCleaner.UI.Helpers;
using NsfCleaner.UI.ViewModels;
using NsfCleaner.UI.ViewModels.Dialogs;
using Microsoft.Extensions.Logging;

namespace NsfCleaner.UI.Services;

/// <summary>What the user chose to clean, and how.</summary>
public sealed record CleanupPlan
{
    public required IReadOnlyList<CleanupCandidate> Items { get; init; }

    public IReadOnlyList<DuplicateGroup> DuplicateGroups { get; init; } = [];

    public DeleteMode Mode { get; init; } = DeleteMode.RecycleBin;

    public bool DeleteCachesPermanently { get; init; }

    public IReadOnlyList<LockOverride> UnlockedItems { get; init; } = [];

    /// <summary>Items that will not go to the Recycle Bin (permanent mode, caches set to permanent, emptying a bin).</summary>
    public IEnumerable<CleanupCandidate> PermanentItems => Items.Where(IsPermanent);

    public bool IsPermanent(CleanupCandidate item) =>
        item.Kind == CandidateKind.RecycleBin
        || Mode == DeleteMode.Permanent
        || (DeleteCachesPermanently && item.Level <= RiskLevel.Regenerable);

    public CleanupRequest ToRequest(bool dryRun) => new()
    {
        Items = Items,
        DuplicateGroups = DuplicateGroups,
        Mode = Mode,
        DeleteCachesPermanently = DeleteCachesPermanently,
        UnlockedItems = UnlockedItems,
        DryRun = dryRun,
    };
}

/// <summary>
/// The one way the UI deletes anything: a warning about open programs whose caches are
/// selected, a confirmation (a pronounced one, with a tick box, whenever anything is deleted
/// permanently), progress with a stop button and a full report at the end. Every run goes
/// through <see cref="CleanupExecutor"/>, which re-checks each item and writes the audit log.
/// </summary>
public sealed partial class CleanupRunner(
    CleanupExecutor executor,
    SettingsService settings,
    IDialogService dialogs,
    IRunningAppsDetector runningApps,
    IShellService shell,
    ILogger<CleanupRunner> logger) : ObservableObject
{
    [ObservableProperty]
    public partial bool IsRunning { get; private set; }

    /// <summary>
    /// Simulates the cleanup and shows what would happen. Returns the real cleanup's result
    /// when the user goes ahead from the preview, otherwise <c>null</c>.
    /// </summary>
    public async Task<CleanupResult?> PreviewAsync(CleanupPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (IsRunning || plan.Items.Count == 0)
        {
            return null;
        }

        var preview = await ExecuteWithProgressAsync(plan, dryRun: true);
        if (preview is null)
        {
            return null;
        }

        var report = CleanupReportDialogViewModel.ForPreview(preview, shell);
        return await dialogs.ShowAsync(report) == DialogChoice.Primary
            ? await RunAsync(plan)
            : null;
    }

    /// <summary>Cleans after the warnings and confirmation; <c>null</c> when the user backed out.</summary>
    public async Task<CleanupResult?> RunAsync(CleanupPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (IsRunning || plan.Items.Count == 0)
        {
            return null;
        }

        if (!await ConfirmOpenProgramsAsync(plan) || !await ConfirmAsync(plan))
        {
            return null;
        }

        var result = await ExecuteWithProgressAsync(plan, dryRun: false);
        if (result is not null)
        {
            await dialogs.ShowAsync(CleanupReportDialogViewModel.ForResult(result, shell));
        }

        return result;
    }

    private async Task<bool> ConfirmOpenProgramsAsync(CleanupPlan plan)
    {
        var ruleIds = plan.Items.Select(i => i.RuleId).ToList();
        while (runningApps.FindRunning(ruleIds) is { Count: > 0 } open)
        {
            var names = string.Join(", ", open.Select(a => a.Name));
            var choice = await dialogs.ShowAsync(new MessageDialogViewModel
            {
                Title = "Açık programlar var",
                Tone = DialogTone.Warning,
                Message = $"Önbelleğini temizleyeceğin şu programlar açık: {names}.",
                Bullets =
                [
                    "Açık bir programın kullandığı dosyalar silinemez; temizlik onları atlayıp gerisine devam eder.",
                    "En iyi sonuç için programları kapatıp yeniden kontrol et (tarayıcı sekmelerin ve oturumların korunur).",
                    "Edge ve Steam kapatılsa da arka planda çalışmayı sürdürebilir; bu durumda devam edebilirsin.",
                ],
                PrimaryText = "Kapattım, tekrar kontrol et",
                SecondaryText = "Yine de devam et",
                TertiaryText = "Vazgeç",
            });

            switch (choice)
            {
                case DialogChoice.Primary:
                    continue;
                case DialogChoice.Secondary:
                    return true;
                default:
                    return false;
            }
        }

        return true;
    }

    private async Task<bool> ConfirmAsync(CleanupPlan plan)
    {
        var permanent = plan.PermanentItems.ToList();
        var recyclable = plan.Items.Where(i => !plan.IsPermanent(i)).ToList();
        var review = plan.Items.Count(i => i.Level == RiskLevel.Review);
        var bullets = new List<string>();

        if (permanent.Count > 0)
        {
            bullets.AddRange(permanent
                .GroupBy(i => i.Category)
                .OrderByDescending(g => g.Sum(i => i.Size))
                .Take(5)
                .Select(g => $"{CategoryInfo.Of(g.Key).Title}: {Format.Count(g.Count(), "öğe")}, {Format.Bytes(g.Sum(i => i.Size))}"));
            if (permanent.Any(i => i.Kind == CandidateKind.RecycleBin))
            {
                bullets.Add("Geri Dönüşüm Kutusu boşaltılır: içindeki dosyalar da kalıcı olarak silinir.");
            }

            if (recyclable.Count > 0)
            {
                bullets.Add($"Ayrıca {Format.Count(recyclable.Count, "öğe")} ({Format.Bytes(recyclable.Sum(i => i.Size))}) Geri Dönüşüm Kutusuna taşınır.");
            }

            if (review > 0)
            {
                bullets.Add($"Seçimde {Format.Count(review, "öğe")} Seviye 3 (inceleme gerekli) var; tek tek baktığından emin ol.");
            }

            var choice = await dialogs.ShowAsync(new MessageDialogViewModel
            {
                Title = "Kalıcı silme",
                Tone = DialogTone.Danger,
                Message = $"{Format.Count(permanent.Count, "öğe")} ({Format.Bytes(permanent.Sum(i => i.Size))}) Geri Dönüşüm Kutusuna gitmeden, kalıcı olarak silinecek. Bu işlem geri alınamaz.",
                Bullets = bullets,
                AcknowledgementText = "Bu dosyaların kalıcı olarak silineceğini ve geri getirilemeyeceğini anlıyorum.",
                PrimaryText = "Kalıcı olarak sil",
                SecondaryText = "Vazgeç",
            });
            return choice == DialogChoice.Primary;
        }

        bullets.Add("İstersen Geri Dönüşüm Kutusundan geri alabilirsin. Disk alanı, kutu boşaltılınca açılır.");
        bullets.Add("Her öğe silinmeden hemen önce yeniden denetlenir; değişen veya korunan öğeler atlanır.");
        if (review > 0)
        {
            bullets.Add($"Seçimde {Format.Count(review, "öğe")} Seviye 3 (inceleme gerekli) var; tek tek baktığından emin ol.");
        }

        var confirm = await dialogs.ShowAsync(new MessageDialogViewModel
        {
            Title = "Temizliği başlat",
            Tone = review > 0 ? DialogTone.Warning : DialogTone.Info,
            Message = $"{Format.Count(recyclable.Count, "öğe")} ({Format.Bytes(recyclable.Sum(i => i.Size))}) Geri Dönüşüm Kutusuna taşınacak.",
            Bullets = bullets,
            PrimaryText = "Temizle",
            SecondaryText = "Vazgeç",
        });
        return confirm == DialogChoice.Primary;
    }

    private async Task<CleanupResult?> ExecuteWithProgressAsync(CleanupPlan plan, bool dryRun)
    {
        var dialog = new ProgressDialogViewModel
        {
            Title = dryRun ? "Simülasyon" : "Temizleniyor",
            Message = dryRun ? "Her öğe silinecekmiş gibi denetleniyor; hiçbir şey silinmiyor." : "Hazırlanıyor…",
        };
        var progress = new Progress<CleanupProgress>(p =>
        {
            dialog.Fraction = p.ItemsTotal == 0 ? null : p.Fraction;
            dialog.Detail = CleanupProgressText.Overall(p);
            dialog.CurrentPath = CleanupProgressText.Location(p);
            dialog.ItemDetail = CleanupProgressText.ItemDetail(p);
            if (!dialog.IsStopping && !dryRun)
            {
                dialog.Message = CleanupProgressText.Activity(p);
            }
        });

        IsRunning = true;
        dialogs.Show(dialog);
        try
        {
            return await executor.ExecuteAsync(plan.ToRequest(dryRun), settings.Current, progress, dialog.StopToken);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "Cleanup failed");
            dialogs.Close(dialog);
            await dialogs.ShowAsync(new MessageDialogViewModel
            {
                Title = "Temizlik yapılamadı",
                Tone = DialogTone.Danger,
                Message = $"Beklenmeyen bir hata oluştu: {ex.Message}",
                Bullets = ["Ayrıntılar günlük dosyasına yazıldı. O ana kadar yapılanlar denetim kaydında."],
                PrimaryText = "Tamam",
            });
            return null;
        }
        finally
        {
            dialogs.Close(dialog);
            IsRunning = false;
        }
    }
}
