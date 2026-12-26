using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using MyLifeHub.Web.Data;
using MyLifeHub.Web.Domain;

namespace MyLifeHub.Web.Services;

public sealed record PendingImport(
    string Token, int UserId, int AccountId, string FileName, string FileHash, string Template,
    ImportPreview Preview, bool AlreadyImported);

public sealed record ImportOutcome(int Inserted, int SkippedDuplicates, bool FileAlreadyImported);

/// <summary>FR-FIN-08: bankaya özgü, metin katmanlı PDF ekstre şablonları.</summary>
public static class PdfStatementTemplates
{
    public sealed record Template(string Name, Regex Line, string DateFormat);

    public static readonly Template[] All =
    {
        new("Genel TR (gg.aa.yyyy · 1.234,56)",
            new Regex(@"^(?<d>\d{2}\.\d{2}\.\d{4})\s+(?<desc>.+?)\s+(?<amt>-?[\d.]+,\d{2})\s*(?<cur>TL|TRY|USD|EUR)?$", RegexOptions.Compiled), "dd.MM.yyyy"),
        new("Eğik çizgili (gg/aa/yyyy · 1,234.56)",
            new Regex(@"^(?<d>\d{2}/\d{2}/\d{4})\s+(?<desc>.+?)\s+(?<amt>-?[\d,]+\.\d{2})\s*(?<cur>TL|TRY|USD|EUR)?$", RegexOptions.Compiled), "dd/MM/yyyy"),
    };

    public static (string Template, List<RawRow> Rows)? Parse(string text)
    {
        var lines = text.Replace("\r", "").Split('\n').Select(l => l.Trim()).ToList();
        (string, List<RawRow>)? best = null;
        foreach (var t in All)
        {
            var rows = new List<RawRow>();
            for (var i = 0; i < lines.Count; i++)
            {
                var m = t.Line.Match(lines[i]);
                if (!m.Success) continue;
                var amt = m.Groups["amt"].Value;
                // İngilizce biçimi ("1,234.56") TR çözümleyicisine uygun hale getir.
                if (t.DateFormat == "dd/MM/yyyy") amt = amt.Replace(",", "").Replace('.', ',');
                rows.Add(new RawRow(i + 1, m.Groups["d"].Value.Replace('/', '.'), m.Groups["desc"].Value, amt, m.Groups["cur"].Value));
            }
            if (rows.Count > 0 && (best is null || rows.Count > best.Value.Item2.Count)) best = (t.Name, rows);
        }
        return best;
    }
}

public sealed class FinanceService
{
    private readonly AppDb _db;
    private readonly UserContext _uc;
    private readonly IMemoryCache _cache;
    private readonly ReminderService _reminders;

    public FinanceService(AppDb db, UserContext uc, IMemoryCache cache, ReminderService reminders)
    { _db = db; _uc = uc; _cache = cache; _reminders = reminders; }

    public async Task<FinanceAccount> DefaultAccount()
    {
        var a = await _db.Accounts.OrderBy(x => x.Id).FirstOrDefaultAsync();
        if (a is null) { a = new FinanceAccount { Name = "Kredi kartı" }; _db.Accounts.Add(a); await _db.SaveChangesAsync(); }
        return a;
    }

    // ---------- İçe aktarma önizlemesi (FR-FIN-01, 08) ----------

    public async Task<(PendingImport? Pending, string? Error)> PrepareImport(string fileName, byte[] bytes, int? accountId = null)
    {
        var check = UploadValidator.Check(fileName, bytes, "csv", "xlsx", "pdf");
        if (!check.Ok) return (null, check.Error);

        IReadOnlyList<RawRow> rows;
        var template = "CSV";
        switch (check.Kind)
        {
            case "csv":
                rows = StatementImport.ReadCsv(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
                break;
            case "xlsx":
                template = "Excel";
                try { rows = ReadXlsx(bytes); }
                catch { return (null, "Excel dosyası okunamadı."); }
                break;
            default:
                var text = string.Join("\n", PdfTools.ExtractPages(bytes));
                var parsed = PdfStatementTemplates.Parse(text);
                if (parsed is null) return (null, "PDF'de desteklenen bir banka ekstresi şablonu bulunamadı. Metin katmanlı ve desteklenen şablonlu bir ekstre yükleyin ya da CSV/Excel kullanın.");
                template = "PDF · " + parsed.Value.Template;
                rows = parsed.Value.Rows;
                break;
        }

        var preview = StatementImport.Preview(rows);
        var acc = accountId ?? (await DefaultAccount()).Id;
        var hash = StatementImport.FileHash(bytes);
        var already = await _db.ImportBatches.AnyAsync(b => b.AccountId == acc && b.FileHash == hash);
        var pending = new PendingImport(Guid.NewGuid().ToString("N"), _db.CurrentUserId, acc, fileName, hash, template, preview, already);
        _cache.Set("imp:" + pending.Token, pending, TimeSpan.FromMinutes(30));
        return (pending, null);
    }

    public PendingImport? GetPending(string token) =>
        _cache.TryGetValue("imp:" + token, out PendingImport? p) && p is not null && p.UserId == _db.CurrentUserId ? p : null;

    private static List<RawRow> ReadXlsx(byte[] bytes)
    {
        using var wb = new XLWorkbook(new MemoryStream(bytes));
        var ws = wb.Worksheets.First();
        var rows = new List<RawRow>();
        var header = ws.FirstRowUsed();
        if (header is null) return rows;
        var heads = header.CellsUsed().ToDictionary(c => TurkishDateParser.Fold(c.GetString()), c => c.Address.ColumnNumber);
        int Col(string key, int fallback) => heads.FirstOrDefault(h => h.Key.Contains(key)).Value is var v && v > 0 ? v : fallback;
        var cDate = Col("tarih", 1); var cDesc = Col("aciklama", 2); var cAmt = Col("tutar", 3); var cCur = heads.Keys.Any(k => k.Contains("para")) ? Col("para", 4) : 0;
        foreach (var r in ws.RowsUsed().Skip(1))
        {
            string D(IXLCell c) => c.DataType == XLDataType.DateTime ? c.GetDateTime().ToString("yyyy-MM-dd") : c.GetString();
            string A(IXLCell c) => c.DataType == XLDataType.Number ? c.GetDouble().ToString(CultureInfo.InvariantCulture) : c.GetString();
            rows.Add(new RawRow(r.RowNumber(), D(r.Cell(cDate)), r.Cell(cDesc).GetString(), A(r.Cell(cAmt)), cCur > 0 ? r.Cell(cCur).GetString() : null));
        }
        return rows;
    }

    /// <summary>
    /// Yalnızca geçerli satırlar aktarılır. İşlem tek transaction'da yazılır (kısmi kayıt oluşmaz) ve
    /// aynı işlem ikinci kez eklenmez (NFR-BUT-01, FR-FIN-02).
    /// </summary>
    public async Task<ImportOutcome> ConfirmImport(string token)
    {
        var p = GetPending(token) ?? throw new InvalidOperationException("Önizleme süresi doldu. Dosyayı yeniden yükleyin.");
        if (p.AlreadyImported || await _db.ImportBatches.AnyAsync(b => b.AccountId == p.AccountId && b.FileHash == p.FileHash))
        {
            _cache.Remove("imp:" + token);
            return new ImportOutcome(0, p.Preview.Valid.Count, true);
        }

        await using var tx = await _db.Database.BeginTransactionAsync();
        var existing = (await _db.Transactions.Where(t => t.AccountId == p.AccountId).Select(t => t.Fingerprint).ToListAsync()).ToHashSet();
        var batch = new ImportBatch { AccountId = p.AccountId, FileName = p.FileName, FileHash = p.FileHash };
        _db.ImportBatches.Add(batch);
        await _db.SaveChangesAsync();

        int inserted = 0, skipped = 0;
        foreach (var t in p.Preview.Valid)
        {
            var fp = StatementImport.Fingerprint(p.AccountId, t);
            if (!existing.Add(fp)) { skipped++; continue; }
            _db.Transactions.Add(new Transaction
            {
                AccountId = p.AccountId, BatchId = batch.Id, Date = t.Date, Description = t.Description,
                Amount = t.Amount, Currency = t.Currency, Category = Categorizer.Suggest(t.Description), Fingerprint = fp,
            });
            inserted++;
        }
        batch.InsertedCount = inserted;
        batch.SkippedDuplicateCount = skipped;
        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        _cache.Remove("imp:" + token);
        await RefreshSubscriptionSuggestions();
        return new ImportOutcome(inserted, skipped, false);
    }

    // ---------- Üyelikler (FR-FIN-05, 06) ----------

    public async Task<int> RefreshSubscriptionSuggestions()
    {
        var txs = (await _db.Transactions.ToListAsync())
            .Select(t => new SpendTx(t.Date, t.Description, t.Amount, t.Currency, t.Category)).ToList();
        var known = (await _db.Subscriptions.ToListAsync()).Select(s => s.ProviderKey).ToHashSet();
        var added = 0;
        foreach (var s in FinanceCalc.DetectSubscriptions(txs))
        {
            var key = FinanceCalc.ProviderKey(s.Provider);
            if (!known.Add(key)) continue;
            var last = s.Transactions[^1].Date;
            _db.Subscriptions.Add(new Subscription
            {
                Name = ToTitle(s.Provider), Amount = s.Amount, Currency = s.Currency, ProviderKey = key,
                Status = SubscriptionStatus.Suggested, RenewalDate = last.AddMonths(1), AmountAnomaly = s.AmountAnomaly,
            });
            added++;
        }
        if (added > 0) await _db.SaveChangesAsync();
        return added;
    }

    private static string ToTitle(string s) => Fmt.Tr.TextInfo.ToTitleCase(s.ToLower(Fmt.Tr));

    /// <summary>Kullanıcı onaylayana kadar aktif üyelik sayısı artmaz.</summary>
    public async Task ApproveSuggestion(int id, DateOnly? renewal, int remindDays)
    {
        var s = await _db.Subscriptions.FirstOrDefaultAsync(x => x.Id == id && x.Status == SubscriptionStatus.Suggested);
        if (s is null) return;
        s.Status = SubscriptionStatus.Active;
        s.RenewalDate = renewal ?? s.RenewalDate;
        s.RemindDaysBefore = remindDays;
        await _db.SaveChangesAsync();
        await _reminders.SyncSubscription(s);
    }

    public async Task SetStatus(int id, SubscriptionStatus status)
    {
        var s = await _db.Subscriptions.FirstOrDefaultAsync(x => x.Id == id);
        if (s is null) return;
        s.Status = status;
        await _db.SaveChangesAsync();
        await _reminders.SyncSubscription(s); // iptal/bitmiş üyelik sonraki uyarıları üretmez
    }

    // ---------- Özetler ----------

    public async Task<List<SpendTx>> AllSpend() =>
        (await _db.Transactions.ToListAsync()).Select(t => new SpendTx(t.Date, t.Description, t.Amount, t.Currency, t.Category)).ToList();
}
