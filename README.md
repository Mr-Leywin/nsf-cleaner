# NSF Cleaner

![Windows 10/11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![Lisans: MIT](https://img.shields.io/badge/lisans-MIT-green)

**NSF Cleaner**, diskinde neyin yer kapladığını gösteren ve yalnızca güvenle silinebilecek dosyaları
temizlemene yardım eden, kurulum gerektirmeyen bir Windows uygulamasıdır. NightShift (NSF) ürün
ailesinin bir parçasıdır; kardeş uygulaması **NSF Shield**'dır.

NSF Cleaner hiçbir şeyi kendiliğinden silmez. Tarama yalnızca okur; bulunanlar risk seviyesine göre
sıralanır, neyin silineceğine sen karar verirsin. Silinenler varsayılan olarak Geri Dönüşüm Kutusu'na
gider.

## İçindekiler

- [Ne yapar?](#ne-yapar)
- [Kurulumsuz kullanım](#kurulumsuz-kullanım)
- [Windows SmartScreen uyarısı](#windows-smartscreen-uyarısı)
- [Güncellemeler](#güncellemeler)
- [Kullanım](#kullanım)
- [4 katmanlı risk sistemi](#4-katmanlı-risk-sistemi)
- [Güvenlik garantileri](#güvenlik-garantileri)
- [Gizlilik ve dosyaların yeri](#gizlilik-ve-dosyaların-yeri)
- [Kaynaktan derleme](#kaynaktan-derleme)
- [Lisans](#lisans)

## Ne yapar?

- **Ana Ekran:** Disklerinin doluluğu, Geri Dönüşüm Kutusu'nun boyutu ve tek tıkla tarama.
- **Sonuçlar:** Temizlenebilecek her şey, 4 risk seviyesinde ve kategorilere ayrılmış hâlde. Her
  önerinin neden yapıldığı yazar. Silmeden önce **simülasyonla** tam olarak ne olacağını görebilirsin.
- **Kopya dosyalar:** İçeriği bayt bayt aynı dosyaları (SHA-256 ile doğrulanmış) bulur. Hangi
  kopyanın kalacağını her satırdaki **Sakla** düğmesiyle sen seçersin. Onlarca grup varsa listenin
  üstündeki kural çubuğuyla tek tıkla karar verebilirsin: en eskisi, en yenisi, en kısa ya da en
  derin yoldaki kalsın; ya da seçtiğin sürücüdeki/klasördeki kalsın veya silinsin. Her gruptan en
  az bir kopya her zaman kalır.
- **Disk Analizi:** Klasör ağacı büyükten küçüğe. Her klasörün boyutu, yüzdesi ve dosya sayısı.
- **İstisnalar:** Dokunulmasını istemediğin klasörleri, dosyaları ve uzantıları ekle (sürükle-bırak
  dahil). Her kural için "taramadan tamamen atla" ya da "yalnızca silmeye karşı kilitle".
- **Geçmiş:** Yapılan her temizliğin kaydı. Ne silindi, ne atlandı ve neden.
- **Ayarlar:** Eşikler (büyük dosya boyutu, "eski" sayılma süresi vb.) ve varsayılan silme yöntemi.
- **Görünüm:** Kenar çubuğundaki "Görünüm" sekmesinde 24 hazır renk teması kategorilere ayrılmış kartlarla seçilir (Nightshift Koyu varsayılan). "Sistem" kartları Windows'un açık/koyu ayarını izler. Aynı sekmede 36 rengin her biri açıklamasıyla tek tek ayarlanarak kendi temanı oluşturabilirsin: renk kutusuna tıkla ya da renk kodu yaz, okunabilirlik (WCAG AA) uyarılarını gör, JSON olarak kopyala ya da web sitesindeki editörden içe aktar. Değişiklikler hemen uygulanır ve kaydedilir. Tasarım dili, `src/Nightshift.Design.Wpf` altındaki Nightshift kitidir; tek exe'ye gömülür.
- **Güncellemeler:** Açılışta GitHub'da yeni sürüm olup olmadığına bakar. Yeni sürümü sen onaylarsan indirir, SHA-256 ile doğrular ve kendini yeniler. Ayarlar'dan kapatılabilir.

## Kurulumsuz kullanım

1. [Releases](../../releases/latest) sayfasından `NSFCleaner.exe` dosyasını indir.
2. İstediğin bir klasöre koy (Masaüstü, Belgeler, USB bellek…) ve çift tıkla.

Kurulum yok, .NET yüklemen de gerekmez: gereken her şey bu tek dosyanın içindedir.

- **Gereksinim:** Windows 10 veya Windows 11, 64 bit (x64)
- **Boyut:** yaklaşık 65 MB

**İndirdiğin dosyayı doğrulamak istersen** PowerShell'de çalıştır ve çıkan değeri Releases
sayfasındaki SHA-256 değeriyle karşılaştır:

```powershell
Get-FileHash .\NSFCleaner.exe -Algorithm SHA256
```

**Yönetici yetkisi:** Uygulama standart kullanıcı olarak açılır ve çoğu iş için bu yeterlidir.
`C:\Windows\Temp` gibi bazı sistem konumlarını taramak ve temizlemek için kenar çubuğundaki
**Yönetici olarak başlat…** düğmesini kullan (Windows izin ister). Yönetici modunda Windows,
Gezgin'den uygulamaya sürükle-bırakmayı engeller; o modda istisnaları **Klasör seç / Dosya seç**
düğmeleriyle ekle.

## Windows SmartScreen uyarısı

İlk açılışta mavi bir **"Windows kişisel bilgisayarınızı korudu"** penceresi çıkabilir. Bunun nedeni
uygulamada **dijital imza olmaması**dır. Kod imzalama sertifikası ücretli bir hizmettir ve bu hobi
amaçlı, açık kaynaklı bir projedir. SmartScreen, henüz az kişinin indirdiği imzasız her uygulama için
bu uyarıyı gösterir. Bu bir virüs bulgusu değildir.

Devam etmek için:

1. **Ek bilgi** bağlantısına tıkla.
2. Yayımcının "Bilinmeyen yayımcı" olduğunu gör ve **Yine de çalıştır**'a bas.

Bu yalnızca ilk açılışta sorulur. Güvenmek için:

- Dosyayı **yalnızca bu deponun Releases sayfasından** indir.
- SHA-256 özetini yukarıdaki komutla karşılaştır.
- İstersen uygulamayı [kaynaktan kendin derle](#kaynaktan-derleme); kodun tamamı bu depodadır.

> Windows 11'de **Akıllı Uygulama Denetimi** (Smart App Control) açıksa, Windows imzasız
> uygulamaları "Yine de çalıştır" seçeneği sunmadan engelleyebilir. Bu durumda uygulamayı
> kaynaktan derleyerek kullanabilirsin.

## Güncellemeler

NSF Cleaner açıldıktan birkaç saniye sonra GitHub'daki son sürüme bakar. Daha yeni bir sürüm varsa
kenar çubuğunda **Yeni sürüm var** kartı çıkar; ayrıntılar Ayarlar'daki **Güncellemeler** bölümündedir.

- **Hiçbir şey sormadan kurulmaz.** **Güncelle**'ye basınca ne olacağı söylenir; onaylarsan yeni
  `NSFCleaner.exe` indirilir.
- **Doğrulanmadan kurulmaz.** İndirilen dosyanın boyutu, sürümde yayımlanan SHA-256 değeri, ürün adı
  ve sürüm numarası denetlenir. Biri tutmazsa dosya silinir, kullandığın sürüm olduğu gibi kalır.
- **Kendini yeniler.** Doğrulanan dosya eski exe'nin yerine konur ve uygulama yeni sürümle yeniden
  açılır. Eski dosya bir sonraki açılışta silinir. Ayarların, istisnaların ve geçmişin korunur.
- **Bağlantı koparsa** indirme kaldığı yerden sürer; yine de tamamlanamazsa hiçbir şey değişmez.
- **Kontrol sende.** "Açılışta güncellemeleri denetle" anahtarıyla kapatılabilir, istenmeyen bir
  sürüm **Bu sürümü atla** ile geçilebilir; **Şimdi denetle** her zaman çalışır.
- **Gizlilik:** Yalnızca `api.github.com` üzerinden bu projenin sürüm listesi okunur ve indirilen
  dosya GitHub'dan gelir. Senden ya da bilgisayarından hiçbir bilgi gönderilmez.

Exe'yi yazma iznin olmayan bir klasöre (ör. `C:\Program Files`) koyduysan ya da uygulamayı kaynaktan
çalıştırıyorsan otomatik kurulum yerine sürüm sayfası açılır.

> 1.0.0 sürümünde güncelleme denetimi yoktu. 1.0.0 kullanıyorsan 1.1.0'ı bir kez elle indir;
> sonraki sürümleri uygulama kendisi bulur.

## Kullanım

1. **Ana Ekran**'da taranacak diskleri seç ve tarama düğmesine bas (örneğin **C: diskini tara**).
   İstersen **Klasör tara** ile tek bir klasörü de tarayabilirsin. Tarama yalnızca okur.
   İstediğin an duraklatabilir ya da iptal edebilirsin. Daha çabuk bir tarama için kopya dosya ve
   kalıntı uygulama verisi aramalarını kapatabilirsin; seçimin hatırlanır.
2. **Sonuçlar** sayfasında önerileri incele. Seviye 1 ve 2 öneriler hazır seçili gelir; Seviye 3
   önerileri tek tek seçersin. Bir seviyenin ya da kategorinin üzerine gelince **Tümünü seç /
   Seçimi kaldır** görünür. Seçtiğin öğenin ayrıntı panelinde onu temizliğe dahil edebilir,
   kilidini bu temizlik için kaldırabilir, istisnalara ekleyebilir ya da konumunu açabilirsin
   (aynıları sağ tık menüsünde de var).
3. Alt çubukta silme yöntemini (**Geri Dönüşüm Kutusu** ya da **Kalıcı sil**) ve yalnızca bu
   temizlik için "Seviye 1-2'yi kalıcı sil" ile "Geri Dönüşüm Kutusunu boşalt" seçeneklerini
   görüp değiştirebilirsin.
4. **Simülasyon**'a bas. Hiçbir şey silinmeden neyin silineceği, neyin hangi nedenle atlanacağı
   listelenir.
5. **Temizle**'ye bas. Seçilenler Geri Dönüşüm Kutusu'na taşınır. Bir yanlışlık olursa oradan
   geri alabilirsin. İlerleme penceresi hangi öğede, kaç dosya ve ne kadar veri işlendiğini gösterir;
   **Durdur** büyük bir klasörde ya da Geri Dönüşüm Kutusu boşaltılırken de şu anki dosya bitince
   durur ve yapılanlar rapora yazılır.
6. Yaptığın her temizliğin kaydını **Geçmiş** sayfasında bulabilirsin.

**Örnek hız:** İki NVMe SSD'de 1,57 milyon dosya (1,33 TB) taranıp analiz edildi. İlk seferde
yaklaşık 65 saniye, Windows'un disk önbelleği sıcakken yaklaşık 27 saniye sürdü; uygulama bu
sırada en fazla 460 MB bellek kullandı. HDD'lerde tarama daha uzun sürer.

## 4 katmanlı risk sistemi

| Seviye | Ne bulur? | Varsayılan |
| --- | --- | --- |
| **1 · Güvenli** | 1 günden eski geçici dosyalar, Windows Update artıkları, Teslim İyileştirme önbelleği, Prefetch, küçük resim önbelleği, çökme dökümleri ve hata raporları, eski günlük dosyaları, Geri Dönüşüm Kutusu, bozuk kısayollar, boş klasörler | Seçili (boş klasörler hariç). Geri Dönüşüm Kutusu'nu boşaltmak kalıcıdır ve her zaman ayrıca onay ister |
| **2 · Önbellek** | Tarayıcı önbellekleri (şifreler, çerezler ve yer imleri hariç), ekran kartı gölgelendirici önbellekleri, Discord/Spotify/Steam gibi uygulama önbellekleri, npm/NuGet/pip gibi paket önbellekleri, IDE önbellekleri, eski projelerin derleme çıktıları | Seçili (silinince yeniden oluşturulur) |
| **3 · İnceleme gerekli** | Büyük dosyalar, eski indirmeler, kopya dosyalar, uzun süredir açılmamış dosyalar, kaldırılmış uygulamalardan kalmış olabilecek klasörler | **Seçili değil:** tek tek bakıp sen karar verirsin |
| **4 · Korumalı** | Windows ve sistem dosyaları, kurulu programlar, sürücü kökleri, kurulum önbelleği ve benzeri kritik konumlar | **Hiçbir koşulda silinemez** |

## Güvenlik garantileri

- **Geri Dönüşüm Kutusu varsayılandır.** Kalıcı silme (Geri Dönüşüm Kutusu'nu boşaltmak dahil)
  ayrı ve belirgin bir onay ister. Ayarlar'daki "Seviye 1–2 önbelleklerini doğrudan sil" seçeneği varsayılan olarak
  kapalıdır.
- **Şüphede koru (fail-closed).** Bir yolun gerçekte nereyi gösterdiği doğrulanamıyorsa, bir bağlantı
  (junction/symlink) korunan bir yere çıkıyorsa ya da bir klasörün içinde korunan bir öğe varsa, o öğe
  korunur ve silinmez. Ağ konumları ve sürücü kökleri hiç silinmez.
- **Silmeden hemen önce yeniden denetim.** Her öğe silinmeden hemen önce yeniden denetlenir. Koruma
  kuralları ve güncel istisnalar yeniden uygulanır; incelenmesi gereken dosyalarda taramadan bu yana
  değişip değişmediğine bakılır. Durumu değişen öğe atlanır ve nedeni raporlanır.
- **Son kopya kilidi.** Kopya dosya gruplarından en az bir kopya her zaman kalır; bir grubun tüm
  kopyalarını silmek mümkün değildir.
- **Kilitli kişisel klasörler.** Masaüstü, Belgeler, Resimler, Videolar ve Müzik varsayılan olarak
  silmeye karşı kilitlidir. Kilitli olanlar ayrıca şunlar:
  - oyun kayıtları (Kayıtlı Oyunlar, My Games, Minecraft dünyaları ve modları, Unity oyun kayıtları),
  - tarayıcı profilleri (Chrome, Edge, Brave, Opera, Firefox),
  - Git depoları,
  - proje dosyaları (`.blend`, `.unity`, `.cs`, `.java`, `.py`, `.psd`).

  Taranırlar ve Disk Analizi'nde görünürler, ama silinmezler. Bir öğenin kilidini ayrıntı
  panelinden ya da sağ tıkla kaldırabilirsin. Bu yalnızca o öğe ve o temizlik için geçerlidir,
  kalıcı olarak kaydedilmez.
- **Açık uygulama uyarısı.** Temizlenecek önbelleği kullanan bir tarayıcı, Discord gibi bir uygulama
  açıksa temizlikten önce uyarılırsın. Kullanımdaki dosyalara dokunulmaz; raporda ayrıca gösterilir.
- **Denetim kaydı.** Her temizlik, her öğenin sonucuyla birlikte kaydedilir. Kayıt yazılamıyorsa hiçbir
  şey silinmez.

> NSF Cleaner dikkatle tasarlandı ve kapsamlı biçimde test edildi. Yine de MIT lisansı gereği
> "olduğu gibi" sunulur. Önemli verilerinin yedeğini tut ve Seviye 3 önerilerini silmeden önce incele.

## Gizlilik ve dosyaların yeri

NSF Cleaner yalnızca güncelleme denetimi için internete bağlanır (GitHub'daki sürüm listesi; Ayarlar'dan
kapatılabilir). Hiçbir veri göndermez ve kayıt defterine yazmaz. Bütün verisi kendi klasöründedir:

| Konum | İçerik |
| --- | --- |
| `%LOCALAPPDATA%\NSF Cleaner\settings.json` | Ayarlar ve istisnalar |
| `%LOCALAPPDATA%\NSF Cleaner\logs\` | Uygulama günlükleri (son 14 dosya). Yazılamazsa uygulama uyarır ve günlüğü `%TEMP%\NSF Cleaner\logs\` altına yazar; hangi dosyaya yazıldığı Ayarlar'da görünür |
| `%LOCALAPPDATA%\NSF Cleaner\history\` | Temizlik kayıtları (Geçmiş sayfası) |
| `%TEMP%\.net\NSFCleaner\` | .NET'in ilk açılışta exe'den çıkardığı yardımcı dosyalar |
| `%TEMP%\NSF Cleaner\update\` | İndirilen güncelleme (kurulunca ya da bir sonraki açılışta silinir) |

**Kaldırmak için** `NSFCleaner.exe`'yi ve yukarıdaki iki klasörü (`%LOCALAPPDATA%\NSF Cleaner` ve
`%TEMP%\.net\NSFCleaner`; varsa `%TEMP%\NSF Cleaner` de) silmen yeterlidir.

## Kaynaktan derleme

Gereksinimler: Windows 10/11 ve [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
Depo kökünde:

```powershell
dotnet build
```

```powershell
dotnet test
```

```powershell
dotnet run --project src/NsfCleaner.UI
```

Testler yalnızca `%TEMP%` altında oluşturulan geçici klasörlerde çalışır; gerçek dosyalarına,
ayarlarına ve Geri Dönüşüm Kutusu'na dokunmaz. Gerçek sistemle çalışan üç test bu yüzden yalnızca
elle başlatılır (`--explicit only`):

- salt okunur disk raporu,
- tarama hızı ölçümü,
- Geri Dönüşüm Kutusu entegrasyonu.

**Taşınabilir tek dosya exe** (`artifacts/publish/NSFCleaner.exe`). Betik exe'nin yanına bir
`.sha256` dosyası yazar, boyutu ve özeti ekrana basar:

```powershell
powershell -ExecutionPolicy Bypass -File scripts/publish.ps1
```

Betik şu komutu çalıştırır:

```powershell
dotnet publish src/NsfCleaner.UI -c Release -r win-x64 -o artifacts/publish
```

Proje yapısı:

| Klasör | İçerik |
| --- | --- |
| `src/NsfCleaner.Core` | Tarama, sınıflandırma, koruma kuralları ve silme motoru (arayüzden bağımsız) |
| `src/NsfCleaner.UI` | WPF arayüzü (MVVM) |
| `tests/NsfCleaner.Tests` | xUnit v3 testleri |
| `scripts/publish.ps1` | Yayın için tek dosya exe üretimi |

## Lisans

[MIT](LICENSE) © 2026 Osman Barış MEDİNE (Mr Leywin)
