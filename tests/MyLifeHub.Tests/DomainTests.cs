using MyLifeHub.Web.Domain;
using Xunit;

namespace MyLifeHub.Tests;

public class DomainTests
{
    private static readonly DateOnly Today = new(2026, 11, 23); // Pazartesi (prototip tarihi)

    [Fact] // FR-TAK-03
    public void Cuma_14_00_te_toplanti_cozulur()
    {
        var r = TurkishDateParser.ParseEventCommand("Cuma 14.00’te toplantı", Today);
        Assert.Equal(new DateOnly(2026, 11, 27), r.Date);
        Assert.Equal(new TimeOnly(14, 0), r.Time);
        Assert.Equal("Toplantı", r.Title);
    }

    [Fact]
    public void Yarin_ve_haftaya_cozulur()
    {
        var y = TurkishDateParser.ParseEventCommand("yarın saat 9:30 diş randevusu", Today);
        Assert.Equal(new DateOnly(2026, 11, 24), y.Date);
        Assert.Equal(new TimeOnly(9, 30), y.Time);
        Assert.Contains("randevusu", y.Title);
    }

    [Fact] // FR-BIL-04
    public void Gecen_yaz_22_Kasim_2026_icin_Haziran_Agustos_2026()
    {
        var r = TurkishDateParser.ResolveRange("Geçen yaz gittiğim otelin adı neydi?", new DateOnly(2026, 11, 22));
        Assert.NotNull(r);
        Assert.Equal(new DateOnly(2026, 6, 1), r!.Start);
        Assert.Equal(new DateOnly(2026, 8, 31), r.End);
    }

    [Fact]
    public void Gecen_yaz_yaz_icindeyken_onceki_yili_verir()
    {
        var r = TurkishDateParser.ResolveRange("geçen yaz", new DateOnly(2026, 7, 10));
        Assert.Equal(new DateOnly(2025, 6, 1), r!.Start);
    }

    [Fact] // FR-TAK-04
    public void Cakisma_yari_acik_aralik()
    {
        DateTime D(int h, int m = 0) => new(2026, 11, 27, h, m, 0);
        var busy = new[] { new TimeSlot(D(15), D(16)) };
        var cand = new TimeSlot(D(15), D(15, 30));
        Assert.Single(Scheduling.FindConflicts(cand, busy));
        var alt = Scheduling.SuggestAlternative(cand, busy, new TimeOnly(8, 0), new TimeOnly(20, 0));
        Assert.Equal(D(16), alt!.Value.Start);
        Assert.Equal(D(16, 30), alt.Value.End);
        // 16.00'da başlayan, 16.00'da biten ile çakışmaz
        Assert.Empty(Scheduling.FindConflicts(new TimeSlot(D(16), D(17)), busy));
    }

    [Fact] // FR-TAK-05
    public void Hatirlatma_etkinlikle_tasinir()
    {
        var a = Scheduling.ReminderTime(new DateTime(2026, 11, 27, 15, 0, 0), 30);
        var b = Scheduling.ReminderTime(new DateTime(2026, 11, 27, 16, 0, 0), 30);
        Assert.Equal(new DateTime(2026, 11, 27, 14, 30, 0), a);
        Assert.Equal(new DateTime(2026, 11, 27, 15, 30, 0), b);
    }

    [Fact] // FR-SOS-02
    public void Yillik_gelecek_yil_listelenir_tek_seferlik_tekrar_etmez()
    {
        var bd = new DateOnly(1980, 12, 3);
        var next = Recurrence.Occurrences(bd, true, new DateOnly(2027, 11, 24), new DateOnly(2027, 12, 24)).ToList();
        Assert.Equal(new[] { new DateOnly(2027, 12, 3) }, next);
        Assert.Empty(Recurrence.Occurrences(new DateOnly(2026, 12, 3), false, new DateOnly(2027, 11, 24), new DateOnly(2027, 12, 24)));
    }

    [Fact] // FR-FIN-01
    public void Gecersiz_tarihli_satir_numarasi_ve_nedeni_gorunur()
    {
        var csv = "Tarih;Açıklama;Tutar;Para Birimi\n01.11.2026;MIGROS;1.234,56;TRY\n31.31.2026;BOZUK;10,00;TRY\n05.11.2026;Okul;-200,00;TRY";
        var p = StatementImport.Preview(StatementImport.ReadCsv(csv));
        Assert.Equal(2, p.Valid.Count);
        Assert.Equal(1234.56m, p.Valid[0].Amount);
        var err = Assert.Single(p.Errors);
        Assert.Equal(3, err.LineNumber);
        Assert.Contains("tarih", err.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FR-FIN-02
    public void Parmak_izi_ayni_islem_icin_aynidir()
    {
        var t = new ParsedTransaction(2, new DateOnly(2026, 11, 1), "MIGROS", 10m, "TRY");
        var t2 = new ParsedTransaction(9, new DateOnly(2026, 11, 1), "migros", 10.00m, "TRY");
        Assert.Equal(StatementImport.Fingerprint(1, t), StatementImport.Fingerprint(1, t2));
        Assert.NotEqual(StatementImport.Fingerprint(1, t), StatementImport.Fingerprint(2, t));
    }

    [Fact] // FR-FIN-04
    public void Net_harcama_para_birimi_bazinda()
    {
        var txs = new[]
        {
            new SpendTx(new DateOnly(2026, 11, 3), "Alışveriş", 1000m, "TRY", "Market"),
            new SpendTx(new DateOnly(2026, 11, 5), "İade", -200m, "TRY", "Market"),
            new SpendTx(new DateOnly(2026, 11, 7), "Yurtdışı", 20m, "USD", "Diğer"),
        };
        var totals = FinanceCalc.MonthlyTotals(txs, 2026, 11);
        var tr = totals.Single(t => t.Currency == "TRY");
        Assert.Equal(1000m, tr.Spending);
        Assert.Equal(200m, tr.Refunds);
        Assert.Equal(800m, tr.Net);
        Assert.Equal(20m, totals.Single(t => t.Currency == "USD").Net);
    }

    [Fact] // FR-FIN-07
    public void Butce_asimi_hesaplanir()
    {
        Assert.Equal(250m, FinanceCalc.Overrun(4000m, 4250m));
        Assert.Null(FinanceCalc.Overrun(4000m, 4000m));
    }

    [Fact] // FR-FIN-05
    public void Uc_ardisik_ay_tekrar_eden_odeme_uyelik_onerir()
    {
        var txs = new[]
        {
            new SpendTx(new DateOnly(2026, 9, 27), "AILE VIDEO UYELIGI 1234", 249m, "TRY", "Eğlence"),
            new SpendTx(new DateOnly(2026, 10, 27), "AILE VIDEO UYELIGI 5678", 249m, "TRY", "Eğlence"),
            new SpendTx(new DateOnly(2026, 11, 27), "AILE VIDEO UYELIGI 9012", 249m, "TRY", "Eğlence"),
            new SpendTx(new DateOnly(2026, 9, 5), "Tek seferlik", 99m, "TRY", "Diğer"),
        };
        var s = Assert.Single(FinanceCalc.DetectSubscriptions(txs));
        Assert.Equal(3, s.Transactions.Count);
        Assert.False(s.AmountAnomaly);
    }

    [Fact]
    public void Iki_ay_yetmez_ve_tutar_degisimi_anomalidir()
    {
        var two = new[]
        {
            new SpendTx(new DateOnly(2026, 10, 27), "X Üyelik", 10m, "TRY", "Diğer"),
            new SpendTx(new DateOnly(2026, 11, 27), "X Üyelik", 10m, "TRY", "Diğer"),
        };
        Assert.Empty(FinanceCalc.DetectSubscriptions(two));
        var changed = two.Prepend(new SpendTx(new DateOnly(2026, 9, 27), "X Üyelik", 8m, "TRY", "Diğer"));
        Assert.True(Assert.Single(FinanceCalc.DetectSubscriptions(changed)).AmountAnomaly);
    }

    [Fact] // NFR-GIZ-01
    public void Yapay_zeka_yukunden_hariç_alanlar_atilir()
    {
        var fields = new[]
        {
            new AiField("person.name", "Elif"), new AiField("person.relation", "Eş"),
            new AiField("person.notes", "ÖZEL NOT"), new AiField("cv.full", "TAM CV"), new AiField("activity", "doğum günü"),
        };
        var kept = AiPayload.Minimize(AiPurpose.MessageDraft, fields);
        Assert.DoesNotContain(kept, f => f.Name is "person.notes" or "cv.full");
        Assert.Equal(3, kept.Count);
    }

    [Fact] // NFR-YER-01 ve kategori
    public void Kategori_onerisi()
    {
        Assert.Equal("Market", Categorizer.Suggest("MİGROS ANKARA"));
        Assert.Equal("Diğer", Categorizer.Suggest("Bilinmeyen"));
    }
}
