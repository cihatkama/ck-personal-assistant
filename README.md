# MyLife HUB – Profesyonel Kişisel Asistan

`files/Kisisel_Asistan_SRS.docx` (SRS V.1.0) ve `files/Kisisel_Asistan_5_Modul_Ekranlari-3.pdf` (ekran tasarımları) temel alınarak yazılmış
**C# / ASP.NET Core (.NET 10) Razor Pages** uygulaması. Veritabanı SQLite (EF Core).

## Çalıştırma

```powershell
dotnet run --project src/MyLifeHub.Web --environment Development --urls http://localhost:5080
```

Development ortamında demo veri (ekran görüntülerindeki Ahmet Özdemir) otomatik tohumlanır. Uygulama **gerçek tarih ve saatle** açılır;
demo kayıtları Kasım 2026'dadır, Takvim'deki ay/yıl seçiciyle o aya gidebilirsiniz. Giriş bilgileri
`src/MyLifeHub.Web/appsettings.Development.json` içindeki `Demo` bölümündedir (e-posta: `ahmet@example.com`). Tohum veri için `Demo:Seed` ayarını kapatın.

SRS örnekleri (ör. "Cuma 14.00'te toplantı" → 27 Kasım) ve kabul betiği saatin **23 Kasım 2026 09:00** olmasını bekler. Bunun için saati sabitleyin:

```powershell
$env:Clock__FixedLocalNow = "2026-11-23T09:00:00"
```

| Ayar | Açıklama |
|---|---|
| `CLAUDE_API_KEY` (ortam değişkeni) | Claude API anahtarı; yalnızca ortam değişkeninden okunur, ayar dosyasına yazılmaz. Yoksa AI özellikleri kapalı kalır, geri kalan her şey çalışır (NFR-AI-02). |
| `Ai:Model` | Varsayılan `claude-sonnet-5-6`. |
| `Clock:TimeZone` | Varsayılan `Europe/Istanbul` (NFR-YER-01). |
| `Database:Path` | SQLite dosyası (varsayılan `App_Data/mylife.db`). |
| `Backup:*` | Günlük yedek (`VACUUM INTO`), 30 gün saklama (NFR-SUR-01). |

AI'yi açmak için (PowerShell, o oturum için):

```powershell
$env:CLAUDE_API_KEY = "<anahtarınız>"
```

## Test

```powershell
dotnet test tests/MyLifeHub.Tests                                  # 26 birim/servis testi
python tests/acceptance/e2e.py <demo-parolası>                     # çalışan sunucuya karşı 50 kabul kontrolü (KT-01…KT-06)
```
`e2e.py` taze (tohumlanmış) bir veritabanı bekler; sunucuyu başlatmadan önce `App_Data/mylife.db` dosyasını silin.

## Mimari

```
src/MyLifeHub.Web
  Domain/     Saf iş kuralları (Türkçe tarih ayrıştırma, çakışma, finans hesapları, AI veri minimizasyonu)
  Data/       EF Core varlıkları, AppDb (kullanıcıya göre global sorgu filtresi), demo tohum verisi
  Services/   CV/PDF/DOCX işleme, finans içe aktarma, takvim, arşiv araması, site yayını, AI istemcisi
  Pages/      6 ekran + giriş/kayıt + herkese açık ziyaretçi sitesi (/p/{slug})
tests/        xUnit testleri ve uçtan uca kabul betiği
docs/         Ekran tasarımı sayfaları (PDF'den)
```

Öne çıkan tasarım kararları:
- **Sahiplik (NFR-GUV-01):** her kullanıcı verisi `IOwned`; `AppDb` tüm bu tablolara `UserId == oturumdaki kullanıcı` filtresi uygular,
  oturumsuz istek hiçbir özel kayıt görmez. Kayıt sahibi sonradan değiştirilemez. Sunucu tarafı test edilmiştir.
- **AI gizliliği (NFR-GIZ-01):** harici sağlayıcıya giden her istek `AiPayload.Minimize` allow-list'inden geçer; tam CV, ekstre satırları ve kişi özel notları hiçbir amaç için allow-list'te yoktur.
- **Yayın (FR-WEB, NFR-BUT-01):** ziyaretçi yalnızca onaylanmış, değişmez sürüm anlık görüntüsünü görür; yayın tek transaction'da ve idempotent anahtarla yapılır.
- **Ekstre aktarımı (FR-FIN, NFR-BUT-01):** önizleme → onay; dosya özeti + işlem parmak izi + tek transaction ile çift kayıt ve kısmi kayıt engellenir.

## SRS kapsamı

Tüm FR/NFR maddeleri için bir uygulama vardır; aşağıdakiler koşullu ya da sınırlıdır:

| Madde | Durum |
|---|---|
| FR-WEB-08, FR-BIL-09 (AI sohbet/karmaşık soru) | `CLAUDE_API_KEY` gerektirir. Anahtarsız durumda anlaşılır durum mesajı gösterilir. **Canlı API ile denenmedi**; yalnızca anahtarsız/hata yolları test edildi. |
| FR-BIL-08 (OCR) | Görsel, kullanıcı onay kutusunu işaretlerse Claude görüntü girdisiyle okunur (`CLAUDE_API_KEY` gerekir). Ayrı bir yerel OCR motoru yok. Metin katmanlı PDF/DOCX/TXT için OCR gerekmez. |
| FR-FIN-08 (banka PDF şablonları) | İki genel metin şablonu (`gg.aa.yyyy · 1.234,56` ve `gg/aa/yyyy · 1,234.56`) var. Belirli bir bankanın gerçek ekstresi verilmediği için bankaya özgü şablon yazılmadı; yeni şablon `PdfStatementTemplates.All` listesine eklenir. |
| FR-WEB-01 (CV) | Metin katmanlı PDF ve DOCX için sezgisel ayrıştırma (başlık satırlarına dayalı). Alışılmadık CV düzenlerinde alanlar eksik gelebilir; hepsi düzenlenebilir. |
| FR-TAK-07 (harici takvim) | `.ics` dosyasından eşitleme (aynı UID güncellenir, kopyalanmaz). Google/Outlook canlı OAuth bağlantısı yok. |
| NFR-GIZ-02 | Silinen kayıt, dosyaları ve arama metniyle birlikte anında silinir (24 saat sınırının içinde). Yedekler 30 gün sonra silinir; bu süre **yapılandırılmıştır ama geri yükleme provası yapılmadı**. |
| NFR-PER-01 | Ölçüm (10 eşzamanlı oturum, 1.000 kayıt) yapılmadı. |
| Veritabanı | `EnsureCreated` kullanılır; EF migration yok. Şema değişirse veritabanı dosyası yeniden oluşturulmalıdır. |
| Görseller | Prototipteki fotoğrafların yerine CSS degradeleri kullanılır. |
