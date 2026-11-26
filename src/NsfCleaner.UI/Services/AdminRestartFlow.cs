using NsfCleaner.UI.ViewModels.Dialogs;

namespace NsfCleaner.UI.Services;

/// <summary>
/// "Yönetici olarak yeniden başlat": explains what changes, asks once, then hands over to the
/// UAC prompt. Not offered while a scan or cleanup is running.
/// </summary>
public sealed class AdminRestartFlow(IElevationService elevation, IDialogService dialogs, ScanWorkflow workflow, CleanupRunner runner)
{
    public bool IsElevated => elevation.IsElevated;

    public bool CanRestart => !elevation.IsElevated && !workflow.IsRunning && !runner.IsRunning;

    /// <summary>Returns a message when the restart did not happen (declined, failed), otherwise <c>null</c>.</summary>
    public async Task<string?> RunAsync()
    {
        if (!CanRestart)
        {
            return null;
        }

        var choice = await dialogs.ShowAsync(new MessageDialogViewModel
        {
            Title = "Yönetici olarak yeniden başlat",
            Tone = DialogTone.Info,
            Message = "NSF Cleaner kapanıp yönetici izniyle yeniden açılacak. Windows bir izin penceresi (UAC) gösterecek.",
            Bullets =
            [
                "Yönetici olarak Windows'un geçici dosyaları, hata raporları ve standart kullanıcıya kapalı klasörler de taranabilir.",
                "Bu oturumdaki tarama sonuçları kapanır; yeni oturumda yeniden tarayabilirsin. Ayarların ve geçmişin korunur.",
                "İzin penceresini başka bir yönetici hesabıyla onaylarsan uygulama o hesabın klasörleriyle çalışır.",
                "Yönetici modunda Windows, Gezgin'den sürükle-bırakmaya izin vermez; İstisnalar sayfasında seçme düğmelerini kullan.",
            ],
            PrimaryText = "Yeniden başlat",
            SecondaryText = "Vazgeç",
        });
        if (choice != DialogChoice.Primary)
        {
            return null;
        }

        return elevation.RestartElevated(out var error) switch
        {
            ElevationRestart.Started => null,
            ElevationRestart.Cancelled => "Yönetici izni verilmedi; uygulama standart kullanıcı olarak çalışmaya devam ediyor.",
            _ => $"Yönetici olarak başlatılamadı: {error}",
        };
    }
}
