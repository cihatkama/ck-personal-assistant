using ClosedXML.Excel;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using MyLifeHub.Web.Data;
using MyLifeHub.Web.Domain;
using MyLifeHub.Web.Services;
using Xunit;

namespace MyLifeHub.Tests;

/// <summary>Veri katmanı ve servisler: SQLite bellek içi veritabanı üzerinde.</summary>
public sealed class ServiceTests : IDisposable
{
    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    private readonly DbContextOptions<AppDb> _opts;
    private readonly IClock _clock = new SystemClock("Europe/Istanbul", new DateTime(2026, 11, 23, 9, 0, 0));

    public ServiceTests()
    {
        _conn.Open();
        _opts = new DbContextOptionsBuilder<AppDb>().UseSqlite(_conn).Options;
        using var db = new AppDb(_opts, new FixedUser(null));
        db.Database.EnsureCreated();
        db.Users.AddRange(new AppUser { Email = "a@x.com", DisplayName = "A" }, new AppUser { Email = "b@x.com", DisplayName = "B" });
        db.SaveChanges();
    }

    public void Dispose() => _conn.Dispose();

    private AppDb Db(int user) => new(_opts, new FixedUser(user));

    private FinanceService Fin(AppDb db)
    {
        var uc = new UserContext(db, _clock);
        return new FinanceService(db, uc, new MemoryCache(new MemoryCacheOptions()), new ReminderService(db, uc));
    }

    [Fact] // NFR-GUV-01
    public void Baska_kullanicinin_kaydi_sorguda_gorunmez_ve_anonim_hicbir_sey_gormez()
    {
        using (var a = Db(1)) { a.People.Add(new Person { Name = "Gizli" }); a.SaveChanges(); }
        using var b = Db(2);
        using var anon = new AppDb(_opts, new FixedUser(null));
        Assert.Empty(b.People.ToList());
        Assert.Empty(anon.People.ToList());
        using var a2 = Db(1);
        Assert.Single(a2.People.ToList());
    }

    [Fact]
    public void Kayit_sahibi_degistirilemez()
    {
        using var a = Db(1);
        var p = new Person { Name = "X" }; a.People.Add(p); a.SaveChanges();
        p.UserId = 2;
        Assert.Throws<InvalidOperationException>(() => a.SaveChanges());
    }

    [Fact] // FR-FIN-01, FR-FIN-02, NFR-BUT-01
    public async Task Csv_ekstre_iki_kez_yuklenince_islem_sayisi_artmaz()
    {
        using var db = Db(1);
        var fin = Fin(db);
        var csv = System.Text.Encoding.UTF8.GetBytes("Tarih;Açıklama;Tutar;Para Birimi\n01.11.2026;MIGROS;100,00;TRY\n02.11.2026;OKUL;250,00;TRY\n99.99.2026;BOZUK;1,00;TRY");
        var (p1, e1) = await fin.PrepareImport("e.csv", csv);
        Assert.Null(e1);
        Assert.Equal(2, p1!.Preview.Valid.Count); Assert.Single(p1.Preview.Errors);
        var o1 = await fin.ConfirmImport(p1.Token);
        Assert.Equal(2, o1.Inserted);
        Assert.Equal(2, await db.Transactions.CountAsync());

        var (p2, _) = await fin.PrepareImport("e.csv", csv);
        Assert.True(p2!.AlreadyImported);
        var o2 = await fin.ConfirmImport(p2.Token);
        Assert.True(o2.FileAlreadyImported);
        Assert.Equal(2, await db.Transactions.CountAsync());

        // Farklı dosya ama aynı işlem: parmak izi yinelenen satırı atlar
        var csv2 = System.Text.Encoding.UTF8.GetBytes("Tarih;Açıklama;Tutar;Para Birimi\n01.11.2026;MIGROS;100,00;TRY\n03.11.2026;YENI;5,00;TRY");
        var (p3, _) = await fin.PrepareImport("e2.csv", csv2);
        var o3 = await fin.ConfirmImport(p3!.Token);
        Assert.Equal(1, o3.Inserted); Assert.Equal(1, o3.SkippedDuplicates);
        Assert.Equal(3, await db.Transactions.CountAsync());
    }

    [Fact] // FR-FIN-01 (Excel şablonu)
    public async Task Xlsx_ekstre_onizlenir()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Ekstre");
        ws.Cell(1, 1).Value = "Tarih"; ws.Cell(1, 2).Value = "Açıklama"; ws.Cell(1, 3).Value = "Tutar"; ws.Cell(1, 4).Value = "Para Birimi";
        ws.Cell(2, 1).Value = new DateTime(2026, 11, 3); ws.Cell(2, 2).Value = "AKARYAKIT"; ws.Cell(2, 3).Value = 1234.56; ws.Cell(2, 4).Value = "TRY";
        ws.Cell(3, 1).Value = "gecersiz"; ws.Cell(3, 2).Value = "X"; ws.Cell(3, 3).Value = 5; ws.Cell(3, 4).Value = "TRY";
        using var ms = new MemoryStream(); wb.SaveAs(ms);
        using var db = Db(1);
        var (p, err) = await Fin(db).PrepareImport("ekstre.xlsx", ms.ToArray());
        Assert.Null(err);
        Assert.Single(p!.Preview.Valid); Assert.Equal(1234.56m, p.Preview.Valid[0].Amount);
        Assert.Equal(3, Assert.Single(p.Preview.Errors).LineNumber);
    }

    [Fact] // FR-FIN-08
    public async Task Metin_katmanli_pdf_ekstre_sablonu_tutar_ve_tarihleri_eslestirir()
    {
        var pdf = PdfTools.Create(new[] { new[] { "ORNEK BANKA KART EKSTRESI", "03.11.2026 MIGROS ANKARA 1.234,56 TL", "09.11.2026 IADE -200,00 TL", "Toplam borc 1.034,56" } });
        using var db = Db(1);
        var (p, err) = await Fin(db).PrepareImport("ekstre.pdf", pdf);
        Assert.Null(err);
        Assert.Equal(2, p!.Preview.Valid.Count);
        Assert.Equal(new DateOnly(2026, 11, 3), p.Preview.Valid[0].Date);
        Assert.Equal(1234.56m, p.Preview.Valid[0].Amount);
        Assert.Equal(-200m, p.Preview.Valid[1].Amount);
    }

    [Fact] // NFR-GUV-02
    public void Yukleme_dogrulamasi()
    {
        Assert.False(UploadValidator.Check("x.pdf", new byte[] { 0x4D, 0x5A, 0x90, 0, 1, 2 }, "pdf").Ok);       // exe, pdf adıyla
        Assert.False(UploadValidator.Check("x.exe", new byte[] { 1, 2, 3 }).Ok);
        Assert.False(UploadValidator.Check("b.pdf", new byte[21 * 1024 * 1024]).Ok);
        Assert.True(UploadValidator.Check("a.pdf", PdfTools.Create(new[] { new[] { "x" } }), "pdf").Ok);
    }

    [Fact] // FR-TAK-05, FR-FIN-06
    public async Task Hatirlatma_etkinlikle_tasinir_silinen_etkinlik_ve_iptal_uyelik_uyari_uretmez()
    {
        using var db = Db(1);
        var uc = new UserContext(db, _clock);
        var rem = new ReminderService(db, uc);
        var cal = new CalendarService(db, uc, rem);
        var (e, _) = await cal.Save(null, "Toplantı", new DateTime(2026, 11, 27, 15, 0, 0), new DateTime(2026, 11, 27, 16, 0, 0), "İş", "", "", 30, null);
        Assert.Equal(uc.ToUtc(new DateTime(2026, 11, 27, 14, 30, 0)), (await db.Reminders.SingleAsync(r => !r.Cancelled)).FireAtUtc);
        await cal.Save(e!.Id, "Toplantı", new DateTime(2026, 11, 27, 16, 0, 0), new DateTime(2026, 11, 27, 17, 0, 0), "İş", "", "", 30, null);
        Assert.Equal(uc.ToUtc(new DateTime(2026, 11, 27, 15, 30, 0)), (await db.Reminders.SingleAsync(r => !r.Cancelled)).FireAtUtc);
        await cal.Delete(e.Id);
        Assert.Empty(await db.Reminders.Where(r => !r.Cancelled).ToListAsync());

        var sub = new Subscription { Name = "Video", Amount = 249m, RenewalDate = new DateOnly(2026, 11, 27), RemindDaysBefore = 3, Status = SubscriptionStatus.Active };
        db.Subscriptions.Add(sub); await db.SaveChangesAsync();
        await rem.SyncSubscription(sub);
        var r1 = await db.Reminders.SingleAsync(r => !r.Cancelled && r.Kind == ReminderKind.Subscription);
        Assert.Equal(uc.ToUtc(new DateTime(2026, 11, 24, 9, 0, 0)), r1.FireAtUtc);
        sub.Status = SubscriptionStatus.Cancelled; await db.SaveChangesAsync();
        await rem.SyncSubscription(sub);
        Assert.Empty(await db.Reminders.Where(r => !r.Cancelled && r.Kind == ReminderKind.Subscription).ToListAsync());
    }

    [Fact] // FR-TAK-06, FR-TAK-07
    public async Task Arsive_ikinci_baglama_kopya_olusturmaz_ve_harici_etkinlik_guncellenir()
    {
        using var db = Db(1);
        var uc = new UserContext(db, _clock);
        var cal = new CalendarService(db, uc, new ReminderService(db, uc));
        var (e, _) = await cal.Save(null, "Çalıştay", new DateTime(2026, 11, 20, 10, 0, 0), new DateTime(2026, 11, 20, 12, 0, 0), "İş", "Ankara", "", null, null);
        var (i1, c1) = await cal.ArchiveEvent(e!.Id, "not");
        var (i2, c2) = await cal.ArchiveEvent(e.Id, null);
        Assert.True(c1); Assert.False(c2); Assert.Equal(i1.Id, i2.Id);
        Assert.Equal(1, await db.Knowledge.CountAsync());

        var ics = "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:abc-1\r\nSUMMARY:Dış toplantı\r\nDTSTART:20261125T120000Z\r\nDTEND:20261125T130000Z\r\nEND:VEVENT\r\nEND:VCALENDAR";
        var (add1, _) = await cal.SyncExternal("ics:t", CalendarService.ParseIcs(ics));
        var (add2, upd2) = await cal.SyncExternal("ics:t", CalendarService.ParseIcs(ics.Replace("Dış toplantı", "Dış toplantı (güncel)")));
        Assert.Equal(1, add1); Assert.Equal(0, add2); Assert.Equal(1, upd2);
        Assert.Equal(1, await db.Events.CountAsync(x => x.ExternalId == "abc-1"));
    }

    [Fact] // FR-BIL-04..06, NFR-AI-01
    public async Task Arsiv_sorgusu_kesin_coklu_ve_bos_sonuc()
    {
        using var db = Db(1);
        var uc = new UserContext(db, new SystemClock("Europe/Istanbul", new DateTime(2026, 11, 22, 10, 0, 0)));
        var ks = new KnowledgeService(db, uc, new Off());
        var datca = new KnowledgeItem { Kind = KnowledgeKind.Activity, Title = "Datça aile tatili", StartDate = new DateOnly(2026, 7, 18), EndDate = new DateOnly(2026, 7, 23), Place = "Datça, Muğla" };
        var eski = new KnowledgeItem { Kind = KnowledgeKind.Activity, Title = "Marmaris tatili", StartDate = new DateOnly(2025, 7, 1), EndDate = new DateOnly(2025, 7, 5), Place = "Marmaris", Summary = "Otel: Eski Otel" };
        db.Knowledge.AddRange(datca, eski); await db.SaveChangesAsync();
        await ks.AttachFile(datca, "onay.pdf", "pdf", PdfTools.Create(new[] { new[] { "REZERVASYON", "Otel: Mavi Zeytin Butik Otel" } }), false, "application/pdf");
        await ks.Reindex(eski);

        var r = await ks.Ask("Geçen yaz gittiğim otelin adı neydi?");
        Assert.Equal(AskStatus.Exact, r.Status);
        Assert.Equal("Mavi Zeytin Butik Otel", r.Answer);
        Assert.NotNull(r.Source?.FileId); Assert.Equal(1, r.Source!.Page);

        var kas = new KnowledgeItem { Kind = KnowledgeKind.Activity, Title = "Kaş tatili", StartDate = new DateOnly(2026, 8, 3), EndDate = new DateOnly(2026, 8, 6), Place = "Kaş", Summary = "Otel: Deniz Otel" };
        db.Knowledge.Add(kas); await db.SaveChangesAsync(); await ks.Reindex(kas);
        var multi = await ks.Ask("Geçen yaz gittiğim otelin adı neydi?");
        Assert.Equal(AskStatus.Multiple, multi.Status); Assert.Equal(2, multi.Options.Count);

        var none = await ks.Ask("Geçen kış gittiğim kayak merkezi neydi?");
        Assert.Equal(AskStatus.None, none.Status);

        await ks.Delete(kas.Id); await ks.Delete(datca.Id);
        Assert.Equal(AskStatus.None, (await ks.Ask("Geçen yaz gittiğim otelin adı neydi?")).Status);
        Assert.Empty(await db.KnowledgeFiles.ToListAsync());
    }

    [Fact] // NFR-BUT-01, FR-WEB-04..07
    public async Task Yayin_onay_idempotent_ve_yeniden_yayin()
    {
        using var db = Db(1);
        var site = new SiteService(db, new UserContext(db, _clock));
        var p = await site.EnsureProfile(); p.Title = "Birinci"; await db.SaveChangesAsync();
        Assert.Null((await site.GetLive((await site.EnsureState()).Slug)).View);   // taslak kapalı
        var v1 = await site.Publish("k1");
        var again = await site.Publish("k1");
        Assert.Equal(v1.Id, again.Id); Assert.Equal(1, await db.PublishedVersions.CountAsync());
        p.Title = "İkinci"; await db.SaveChangesAsync();
        var slug = (await site.EnsureState()).Slug;
        Assert.Equal("Birinci", (await site.GetLive(slug)).View!.Profile.Title);   // yayımlanana kadar eski kalır
        var v2 = await site.Publish("k2");
        Assert.Equal("İkinci", (await site.GetLive(slug)).View!.Profile.Title);
        await site.Republish(v1.Id);
        Assert.Equal("Birinci", (await site.GetLive(slug)).View!.Profile.Title);
        await site.Unpublish();
        Assert.Null((await site.GetLive(slug)).View);
    }

    [Fact] // FR-WEB-01
    public void Cv_ayristirma_bos_alan_bos_kalir()
    {
        var cv = CvParser.Parse(SampleFiles.SampleCvText);
        Assert.Equal("Ahmet Özdemir", cv.FullName); Assert.Equal("Strateji ve Planlama Uzmanı", cv.Title);
        Assert.Equal(2, cv.Education.Count); Assert.Equal(2, cv.Experience.Count); Assert.Contains("Veri analizi", cv.Skills);
        var minimal = CvParser.Parse("Ayşe Yılmaz\nMühendis");
        Assert.Empty(minimal.Education); Assert.Empty(minimal.Experience); Assert.Empty(minimal.Skills); Assert.Equal("", minimal.Email);
    }

    private sealed class Off : IAiClient
    {
        public bool IsConfigured => false;
        public Task<AiResult> CompleteAsync(AiPurpose p, string i, IEnumerable<AiField> f, CancellationToken ct = default) => Task.FromResult(AiResult.Fail("kapalı"));
        public Task<AiResult> OcrAsync(byte[] image, string mediaType, CancellationToken ct = default) => Task.FromResult(AiResult.Fail("kapalı"));
    }
}
