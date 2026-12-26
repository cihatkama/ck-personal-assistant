using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MyLifeHub.Web.Domain;
using MyLifeHub.Web.Services;

namespace MyLifeHub.Web.Data;

/// <summary>Ekran görüntülerindeki kurgusal verileri (Ahmet Özdemir) tohumlar. Yalnızca Demo:Seed=true iken ve veritabanı boşken çalışır.</summary>
public static class Seed
{
    public const string DemoEmail = "ahmet@example.com";

    public static async Task Run(IServiceProvider sp, string demoPassword)
    {
        using var scope = sp.CreateScope();
        var rootDb = scope.ServiceProvider.GetRequiredService<AppDb>();
        await rootDb.Database.EnsureCreatedAsync();
        if (await rootDb.Users.AnyAsync(u => u.Email == DemoEmail)) return;

        var hasher = new PasswordHasher<AppUser>();
        var user = new AppUser { Email = DemoEmail, DisplayName = "Ahmet Özdemir" };
        user.PasswordHash = hasher.HashPassword(user, demoPassword);
        rootDb.Users.Add(user);
        await rootDb.SaveChangesAsync();

        // Kullanıcı bağlamıyla ayrı bir kapsam: tüm kayıtlar sahibine yazılır.
        var opts = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDb>>();
        var clock = scope.ServiceProvider.GetRequiredService<IClock>();
        using var db = new AppDb(opts, new FixedUser(user.Id));
        var uc = new UserContext(db, clock);
        var reminders = new ReminderService(db, uc);

        DateTime At(int day, int h, int m = 0, int month = 11) => uc.ToUtc(new DateTime(2026, month, day, h, m, 0));

        // --- Profil ---
        db.Profiles.Add(new Profile
        {
            FullName = "Ahmet Özdemir", Title = "Strateji ve Planlama Uzmanı",
            Bio = "Kamu hizmetlerinde stratejik planlama, performans izleme ve proje koordinasyonu.",
            Education = "Ankara Bilim Üniversitesi, Kamu Yönetimi Yüksek Lisans, 2014\nAnkara Bilim Üniversitesi, Siyaset Bilimi ve Kamu Yönetimi Lisans, 2011",
            Experience = "Strateji ve Planlama Uzmanı, Kamu Kurumu, 2018 – Günümüz\nProje Koordinatörü, Kalkınma Ajansı, 2014 – 2018",
            Skills = "Stratejik planlama, Performans izleme, Proje yönetimi, Veri analizi",
            Email = DemoEmail, Phone = "0532 000 00 00", HomeAddress = "Çankaya, Ankara", ContactSectionOpen = true,
        });

        // --- Kişiler ve önemli günler ---
        var elif = new Person { Name = "Elif Özdemir", Relation = "Eşi", PrivateNotes = "Çiçek sever." };
        var deniz = new Person { Name = "Deniz Özdemir", Relation = "Çocuğu" };
        var ege = new Person { Name = "Ege Özdemir", Relation = "Çocuğu" };
        var murat = new Person { Name = "Murat Kaya", Relation = "Arkadaşı", PrivateNotes = "Kahve: sade filtre." };
        db.People.AddRange(elif, deniz, ege, murat);
        await db.SaveChangesAsync();

        var dates = new[]
        {
            new ImportantDate { PersonId = deniz.Id, Title = "Deniz’in okul gösterisi", Date = new DateOnly(2026, 11, 25), Time = new TimeOnly(17, 30), Yearly = false, RemindDaysBefore = 1 },
            new ImportantDate { PersonId = elif.Id, Title = "Evlilik yıldönümü", Date = new DateOnly(2012, 11, 28), Yearly = true, RemindDaysBefore = 7 },
            new ImportantDate { PersonId = murat.Id, Title = "Murat ile buluşma", Date = new DateOnly(2026, 11, 29), Time = new TimeOnly(11, 0), Place = "Ankara", Yearly = false, RemindDaysBefore = 1 },
            new ImportantDate { Title = "Annemin doğum günü", Date = new DateOnly(1958, 12, 3), Yearly = true, RemindDaysBefore = 7 },
        };
        db.ImportantDates.AddRange(dates);
        await db.SaveChangesAsync();
        foreach (var d in dates) await reminders.SyncImportantDate(d);

        // --- Takvim (23–29 Kasım 2026) ---
        CalendarEvent Ev(string title, DateTime s, int minutes, string cat, string place = "", int? person = null) =>
            new() { Title = title, StartUtc = s, EndUtc = s.AddMinutes(minutes), Category = cat, Place = place, PersonId = person, ReminderMinutesBefore = 30 };
        var events = new[]
        {
            Ev("Hafta açılışı", At(23, 9, 30), 60, EventCategories.Work, "Toplantı odası 2"),
            Ev("Bütçe oturumu", At(24, 14), 90, EventCategories.Work),
            Ev("Okul gösterisi", At(25, 17, 30), 90, EventCategories.Family, "Deniz’in okulu", deniz.Id),
            Ev("Yürüyüş", At(26, 12, 30), 60, EventCategories.Personal),
            Ev("Birim toplantısı", At(27, 15), 60, EventCategories.Work),
            Ev("Yıldönümü", At(28, 19), 120, EventCategories.Family, "", elif.Id),
            Ev("Murat ile kahve", At(29, 11), 60, EventCategories.Personal, "Ankara", murat.Id),
        };
        db.Events.AddRange(events);
        await db.SaveChangesAsync();
        foreach (var e in events) await reminders.SyncEvent(e);

        var datcaEvent = new CalendarEvent
        {
            Title = "Datça aile tatili", StartUtc = At(18, 0, 0, 7), EndUtc = At(23, 12, 0, 7),
            Category = EventCategories.Family, Place = "Datça, Muğla", Completed = true,
        };
        db.Events.Add(datcaEvent);
        await db.SaveChangesAsync();

        // --- Kişisel Bilgi Merkezi ---
        var datca = new KnowledgeItem
        {
            Kind = KnowledgeKind.Activity, Title = "Datça aile tatili", Summary = "Aile ile bir haftalık yaz tatili.",
            StartDate = new DateOnly(2026, 7, 18), EndDate = new DateOnly(2026, 7, 23), Place = "Datça, Muğla",
            Collection = "Seyahatler", EventId = datcaEvent.Id,
        };
        var beypazari = new KnowledgeItem
        {
            Kind = KnowledgeKind.Activity, Title = "Beypazarı hafta sonu gezisi", Summary = "Günübirlik hafta sonu gezisi.",
            StartDate = new DateOnly(2026, 10, 10), EndDate = new DateOnly(2026, 10, 10), Place = "Beypazarı, Ankara", Collection = "Seyahatler",
        };
        var sunum = new KnowledgeItem
        {
            Kind = KnowledgeKind.Document, Title = "Kamu Verisi Sunumu", Summary = "Kamu verisinin açılması üzerine konferans sunumu.",
            StartDate = new DateOnly(2025, 11, 12), EndDate = new DateOnly(2025, 11, 12), Place = "Ankara Kongre Merkezi", Collection = "Kariyer",
        };
        var okul = new KnowledgeItem
        {
            Kind = KnowledgeKind.Document, Title = "Deniz’in okul gösterisi", Summary = "Yıl sonu gösterisi, 22 Mayıs.",
            StartDate = new DateOnly(2026, 5, 22), EndDate = new DateOnly(2026, 5, 22), Place = "Deniz’in okulu, Ankara", Collection = "Aile", PersonId = deniz.Id,
        };
        var calistay = new KnowledgeItem
        {
            Kind = KnowledgeKind.Activity, Title = "Kamu Verisi Çalıştayı", Shareable = true,
            Summary = "Kamu verisinin açılması ve yeniden kullanımı üzerine konuşmacı olarak katıldığım çalıştay.",
            StartDate = new DateOnly(2026, 11, 20), EndDate = new DateOnly(2026, 11, 20), Place = "Ankara", Collection = "Kariyer",
            Url = "https://example.org/etkinlik/kamu-verisi-calistayi",
        };
        db.Knowledge.AddRange(datca, beypazari, sunum, okul, calistay);
        await db.SaveChangesAsync();

        var ks = new KnowledgeService(db, uc, new DisabledAi());
        var pdf = PdfTools.Create(new[]
        {
            new[]
            {
                "REZERVASYON ONAYI", "",
                "Otel: Mavi Zeytin Butik Otel", "Konum: Datca, Mugla",
                "Giris: 18 Temmuz 2026", "Cikis: 23 Temmuz 2026",
                "Misafir: Ahmet Ozdemir", "Rezervasyon no: MZ-48213", "Durum: Onaylandi",
            },
        });
        await ks.AttachFile(datca, "Datça rezervasyon onayı.pdf", "pdf", pdf, false, "application/pdf");
        foreach (var k in new[] { beypazari, sunum, okul, calistay }) await ks.Reindex(k);

        // --- Finans ---
        var acc = new FinanceAccount { Name = "Kredi kartı" };
        db.Accounts.Add(acc);
        await db.SaveChangesAsync();

        void Tx(int month, int day, string desc, decimal amount, string cat, string cur = "TRY")
        {
            var t = new ParsedTransaction(0, new DateOnly(2026, month, day), desc, amount, cur);
            db.Transactions.Add(new Transaction
            {
                AccountId = acc.Id, Date = t.Date, Description = desc, Amount = amount, Currency = cur, Category = cat,
                Fingerprint = StatementImport.Fingerprint(acc.Id, t),
            });
        }

        // Her ay için toplamlar: Kasım tam olarak prototiptir (Market 9.240, Eğitim 6.800, Ulaşım 3.650, Diğer 8.730 = 28.420 ₺).
        foreach (var (month, f) in new[] { (9, 0.918m), (10, 0.962m), (11, 1m) })
        {
            decimal R(decimal v) => Math.Round(v * f, 0);
            var market = R(9440m);
            Tx(month, 3, "MİGROS ANKARA", market / 2, "Market");
            Tx(month, 17, "CARREFOURSA", market - market / 2, "Market");
            if (month == 11) Tx(month, 14, "MARKET İADE", -200m, "Market");
            Tx(month, 9, "ÖZEL KOLEJ ÜCRETİ", R(5500m), "Eğitim");
            Tx(month, 12, "KURS ÜCRETİ", R(1300m), "Eğitim");
            Tx(month, 6, "AKARYAKIT OPET", R(2150m), "Ulaşım");
            Tx(month, 19, "TOPLU TAŞIMA / OTOPARK", R(1500m), "Ulaşım");
            Tx(month, 27, "AILE VIDEO UYELIGI", 249m, "Diğer");
            Tx(month, 15, "BULUT DEPOLAMA 2TB", 129m, "Diğer");
            Tx(month, 5, "SPOR SALONU ÜYELİĞİ", 899m, "Diğer");
            Tx(month, 8, "MOBİL HAT FATURASI", 650m, "Diğer");
            Tx(month, 2, "DİJİTAL GAZETE", 223m, "Diğer");
            Tx(month, 21, "DİJİTAL DERGİ ABONELİĞİ", 79m, "Diğer");
            Tx(month, 22, "GENEL HARCAMA", R(6501m), "Diğer");
        }
        Tx(11, 21, "YURTDIŞI ABONELİK", 20m, "Diğer", "USD");
        db.Budgets.AddRange(
            new Budget { Category = "Market", MonthlyLimit = 9000m }, new Budget { Category = "Eğitim", MonthlyLimit = 7000m });
        await db.SaveChangesAsync();

        Subscription Sub(string name, decimal amt, DateOnly renew, string key, SubscriptionStatus st = SubscriptionStatus.Active) =>
            new() { Name = name, Amount = amt, RenewalDate = renew, ProviderKey = key, Status = st, RemindDaysBefore = 3 };
        var subs = new[]
        {
            Sub("Aile video üyeliği", 249m, new DateOnly(2026, 11, 27), FinanceCalc.ProviderKey("AILE VIDEO UYELIGI")),
            Sub("Bulut depolama", 129m, new DateOnly(2026, 11, 30), FinanceCalc.ProviderKey("BULUT DEPOLAMA 2TB")),
            Sub("Spor salonu üyeliği", 899m, new DateOnly(2026, 12, 5), FinanceCalc.ProviderKey("SPOR SALONU ÜYELİĞİ")),
            Sub("Mobil hat", 650m, new DateOnly(2026, 12, 8), FinanceCalc.ProviderKey("MOBİL HAT FATURASI")),
            Sub("Dijital gazete", 223m, new DateOnly(2026, 12, 2), FinanceCalc.ProviderKey("DİJİTAL GAZETE")),
            Sub("Dijital dergi aboneliği", 79m, new DateOnly(2026, 12, 21), FinanceCalc.ProviderKey("DİJİTAL DERGİ ABONELİĞİ"), SubscriptionStatus.Suggested),
        };
        db.Subscriptions.AddRange(subs);
        await db.SaveChangesAsync();
        foreach (var s in subs.Where(s => s.Status == SubscriptionStatus.Active)) await reminders.SyncSubscription(s);

        // Site durumu
        var site = new SiteService(db, uc);
        await site.EnsureState();
    }

    private sealed class DisabledAi : IAiClient
    {
        public bool IsConfigured => false;
        public Task<AiResult> CompleteAsync(AiPurpose p, string i, IEnumerable<AiField> f, CancellationToken ct = default) => Task.FromResult(AiResult.Fail("kapalı"));
        public Task<AiResult> OcrAsync(byte[] image, string mediaType, CancellationToken ct = default) => Task.FromResult(AiResult.Fail("kapalı"));
    }
}
