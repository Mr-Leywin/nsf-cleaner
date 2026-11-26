namespace NsfCleaner.Core.Protection;

/// <summary>Turkish explanations of <see cref="ProtectionReason"/> for the UI and the audit log.</summary>
public static class ProtectionReasonText
{
    public static string Describe(ProtectionReason reason) => reason switch
    {
        ProtectionReason.None => "Korunmuyor",
        ProtectionReason.InvalidPath => "Geçersiz veya güvenle işlenemeyen yol",
        ProtectionReason.NetworkPath => "Ağ konumu",
        ProtectionReason.UnresolvablePath => "Gerçekte nereyi gösterdiği doğrulanamadı",
        ProtectionReason.VolumeRoot => "Sürücü kökü",
        ProtectionReason.VolumeSystemArea => "Sürücünün sistem alanı",
        ProtectionReason.WindowsDirectory => "Windows klasörü",
        ProtectionReason.SystemComponent => "Windows bileşeni",
        ProtectionReason.CriticalFolder => "Kritik klasör (kendisi silinemez)",
        ProtectionReason.ProgramFilesApplication => "Kurulu program",
        ProtectionReason.ProgramFilesExecutable => "Program dosyası",
        ProtectionReason.InstallerCache => "Kurulum önbelleği (onarma/kaldırma için gerekli)",
        ProtectionReason.SystemProgramData => "Windows verisi",
        ProtectionReason.ApplicationData => "NSF Cleaner'ın kendi dosyası",
        ProtectionReason.ProtectedLinkTarget => "Korunan bir konuma giden bağlantı",
        ProtectionReason.ContainsProtectedItem => "İçinde korunan bir öğe var",
        ProtectionReason.SystemProfile => "Varsayılan kullanıcı şablonu",
        _ => reason.ToString(),
    };
}
