using NsfCleaner.Core.Cleanup;

namespace NsfCleaner.UI.ViewModels;

/// <summary>
/// User-facing name, plain-language "why is this offered?" text and icon of a cleanup category.
/// The explanations avoid jargon: they say what the files are and what happens without them.
/// </summary>
public sealed record CategoryInfo(CleanupCategory Category, string Title, string Why, string Glyph)
{
    private static readonly Dictionary<CleanupCategory, CategoryInfo> Map = new CategoryInfo[]
    {
        new(CleanupCategory.TempFiles, "Geçici dosyalar",
            "Windows'un ve programların işleri bitince geride bıraktığı dosyalar. Yalnızca 1 günden eski olanlar seçilir; açık bir programın kullandıkları atlanır.", ""),
        new(CleanupCategory.WindowsUpdate, "Windows Update artıkları",
            "Kurulmuş güncellemelerin indirme dosyaları. Gerekirse Windows bunları yeniden indirir.", ""),
        new(CleanupCategory.DeliveryOptimization, "Teslim İyileştirme önbelleği",
            "Güncellemeleri ağdaki diğer bilgisayarlarla paylaşmak için tutulan kopyalar. Silinmeleri güncellemeleri etkilemez.", ""),
        new(CleanupCategory.Prefetch, "Prefetch dosyaları",
            "Programların daha hızlı açılması için Windows'un tuttuğu ipuçları. Windows bunları kendisi yeniden oluşturur; sonraki birkaç açılış biraz yavaş olabilir.", ""),
        new(CleanupCategory.ThumbnailCache, "Küçük resim önbelleği",
            "Dosya Gezgini'ndeki önizleme resimleri ve simgeler. Klasörleri açtıkça yeniden oluşturulur.", ""),
        new(CleanupCategory.CrashDumps, "Çökme dökümleri ve hata raporları",
            "Çöken programların hata ayıklama kayıtları. Sorunu bir geliştiriciye bildirmeyeceksen gereksizdir.", ""),
        new(CleanupCategory.OldLogs, "Eski günlük dosyaları",
            "Programların tuttuğu eski çalışma kayıtları (.log). Programlar yenilerini yazmaya devam eder.", ""),
        new(CleanupCategory.RecycleBin, "Geri Dönüşüm Kutusu",
            "Daha önce sildiğin dosyalar. Kutu boşaltılınca bu dosyalar kalıcı olarak silinir ve geri getirilemez.", ""),
        new(CleanupCategory.EmptyFolders, "Boş klasörler",
            "İçinde hiç dosya olmayan, bir haftadır değişmeyen klasörler. Yer kazandırmazlar ve bazı programlar onları bilerek tutar; bu yüzden varsayılan olarak seçili değiller.", ""),
        new(CleanupCategory.BrokenShortcuts, "Bozuk kısayollar",
            "Gösterdiği dosya veya program artık bulunmayan kısayollar.", ""),
        new(CleanupCategory.BrowserCache, "Tarayıcı önbellekleri",
            "Ziyaret ettiğin sitelerin geçici kopyaları. Şifreler, çerezler, yer imleri ve geçmiş korunur; siteler ilk açılışta biraz daha yavaş yüklenir.", ""),
        new(CleanupCategory.GpuShaderCache, "Ekran kartı gölgelendirici önbellekleri",
            "Ekran kartı sürücüsünün oyunlar için önceden hazırladığı gölgelendiriciler. Silinirse oyunlar ilk açılışta bunları yeniden hazırlar (kısa takılmalar olabilir).", ""),
        new(CleanupCategory.AppCache, "Uygulama önbellekleri",
            "Discord, Spotify, Steam gibi uygulamaların önbellekleri ve eski kayıtları. Uygulama gerektiğinde yeniden oluşturur.", ""),
        new(CleanupCategory.PackageCache, "Paket yöneticisi önbellekleri",
            "npm, NuGet, pip, Gradle gibi geliştirme araçlarının indirdiği paketler. Bir proje gerektirdiğinde yeniden indirilir.", ""),
        new(CleanupCategory.IdeCache, "Geliştirme ortamı önbellekleri",
            "VS Code, JetBrains ve Visual Studio'nun önbellekleri. Program bir sonraki açılışta yeniden oluşturur.", ""),
        new(CleanupCategory.DevBuildOutput, "Eski projelerin derleme çıktıları",
            "Bir süredir dokunulmayan projelerin bin, obj, node_modules, Library gibi klasörleri. Kaynak dosyalara dokunulmaz; proje yeniden derlenince geri gelirler.", ""),
        new(CleanupCategory.LargeFiles, "Büyük dosyalar",
            "Diskte çok yer kaplayan dosyalar. Hâlâ ihtiyacın olabilir: tek tek bakıp karar ver.", ""),
        new(CleanupCategory.OldDownloads, "Eski indirmeler",
            "İndirilenler klasöründe uzun süredir duran kurulum dosyaları ve arşivler. Kurulumu yaptıysan genellikle gereksizdirler.", ""),
        new(CleanupCategory.Duplicates, "Kopya dosyalar",
            "İçeriği bayt bayt aynı (SHA-256 ile doğrulanmış) dosyalar. Her gruptan en az bir kopya her zaman kalır.", ""),
        new(CleanupCategory.StaleFiles, "Uzun süredir kullanılmayan dosyalar",
            "Aylardır açılmamış ve değiştirilmemiş büyük dosyalar. Arşivlemek veya silmek için gözden geçir.", ""),
        new(CleanupCategory.OrphanedAppData, "Kaldırılmış uygulama kalıntıları",
            "Artık yüklü görünmeyen uygulamalardan kalmış olabilecek ayar klasörleri. Emin değilsen dokunma; taşınabilir (kurulumsuz) bir programa ait olabilir.", ""),
    }.ToDictionary(i => i.Category);

    public static CategoryInfo Of(CleanupCategory category) => Map[category];
}
