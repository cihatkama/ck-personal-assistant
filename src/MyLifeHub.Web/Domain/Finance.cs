using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MyLifeHub.Web.Domain;

public sealed record RawRow(int LineNumber, string? Date, string? Description, string? Amount, string? Currency);

public sealed record ParsedTransaction(int LineNumber, DateOnly Date, string Description, decimal Amount, string Currency)
{
    /// <summary>Negatif tutar iade, pozitif tutar harcama olarak yorumlanır.</summary>
    public bool IsRefund => Amount < 0;
}

public sealed record RowError(int LineNumber, string Reason);

public sealed record ImportPreview(IReadOnlyList<ParsedTransaction> Valid, IReadOnlyList<RowError> Errors);

public static class StatementImport
{
    private static readonly CultureInfo Tr = new("tr-TR");
    private static readonly string[] DateFormats = { "dd.MM.yyyy", "d.M.yyyy", "yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy" };

    public static IReadOnlyList<RawRow> ReadCsv(string text)
    {
        var rows = new List<RawRow>();
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (lines.Length == 0) return rows;
        var sep = DetectSeparator(lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? "");
        var first = true;
        var lineNo = 0;
        int iDate = 0, iDesc = 1, iAmt = 2, iCur = 3;
        foreach (var line in lines)
        {
            lineNo++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            var cells = SplitCsvLine(line, sep);
            if (first)
            {
                first = false;
                // Başlık satırı mı?
                var folded = cells.Select(TurkishDateParser.Fold).ToList();
                if (folded.Any(c => c.Contains("tarih") || c.Contains("date")))
                {
                    int Find(params string[] keys) => folded.FindIndex(c => keys.Any(c.Contains));
                    iDate = Math.Max(0, Find("tarih", "date"));
                    var d = Find("aciklama", "description", "islem");
                    iDesc = d >= 0 ? d : 1;
                    var a = Find("tutar", "amount");
                    iAmt = a >= 0 ? a : 2;
                    iCur = Find("para", "currency", "doviz");
                    continue;
                }
            }
            string? Get(int i) => i >= 0 && i < cells.Count ? cells[i] : null;
            rows.Add(new RawRow(lineNo, Get(iDate), Get(iDesc), Get(iAmt), Get(iCur)));
        }
        return rows;
    }

    private static char DetectSeparator(string header)
    {
        var counts = new[] { ';', ',', '\t' }.Select(c => (c, n: header.Count(x => x == c))).OrderByDescending(x => x.n).First();
        return counts.n == 0 ? ',' : counts.c;
    }

    private static List<string> SplitCsvLine(string line, char sep)
    {
        var cells = new List<string>();
        var sb = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else sb.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == sep) { cells.Add(sb.ToString().Trim()); sb.Clear(); }
            else sb.Append(c);
        }
        cells.Add(sb.ToString().Trim());
        return cells;
    }

    /// <summary>Satırları doğrular; geçersiz satırın numarası ve nedeni raporlanır (FR-FIN-01).</summary>
    public static ImportPreview Preview(IEnumerable<RawRow> rows, string defaultCurrency = "TRY")
    {
        var valid = new List<ParsedTransaction>();
        var errors = new List<RowError>();
        foreach (var r in rows)
        {
            if (!TryParseDate(r.Date, out var date)) { errors.Add(new RowError(r.LineNumber, $"Geçersiz tarih: '{r.Date}'")); continue; }
            if (string.IsNullOrWhiteSpace(r.Description)) { errors.Add(new RowError(r.LineNumber, "Açıklama boş")); continue; }
            if (!TryParseAmount(r.Amount, out var amount, out var curFromAmount)) { errors.Add(new RowError(r.LineNumber, $"Geçersiz tutar: '{r.Amount}'")); continue; }
            var cur = NormalizeCurrency(string.IsNullOrWhiteSpace(r.Currency) ? curFromAmount ?? defaultCurrency : r.Currency!);
            if (cur is null) { errors.Add(new RowError(r.LineNumber, $"Geçersiz para birimi: '{r.Currency}'")); continue; }
            valid.Add(new ParsedTransaction(r.LineNumber, date, r.Description.Trim(), amount, cur));
        }
        return new ImportPreview(valid, errors);
    }

    public static bool TryParseDate(string? s, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        return DateOnly.TryParseExact(s.Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    /// <summary>"1.234,56", "1234.56", "-200,00 TL", "20 USD" biçimlerini çözer.</summary>
    public static bool TryParseAmount(string? s, out decimal amount, out string? currency)
    {
        amount = 0; currency = null;
        if (string.IsNullOrWhiteSpace(s)) return false;
        var t = s.Trim();
        var m = Regex.Match(t, @"(TL|TRY|₺|USD|\$|EUR|€|GBP|£)", RegexOptions.IgnoreCase);
        if (m.Success) { currency = NormalizeCurrency(m.Value); t = t.Replace(m.Value, "", StringComparison.OrdinalIgnoreCase).Trim(); }
        t = t.Replace(" ", "");
        if (!Regex.IsMatch(t, @"^[+-]?[\d.,]+$")) return false;
        var lastComma = t.LastIndexOf(',');
        var lastDot = t.LastIndexOf('.');
        string normalized;
        if (lastComma >= 0 && lastDot >= 0)
            normalized = lastComma > lastDot ? t.Replace(".", "").Replace(',', '.') : t.Replace(",", "");
        else if (lastComma >= 0)
            normalized = t.Replace(',', '.');
        else if (lastDot >= 0 && t.Count(c => c == '.') > 1)
            normalized = t.Replace(".", "");
        else
            normalized = t;
        return decimal.TryParse(normalized, NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out amount);
    }

    public static string? NormalizeCurrency(string c) => c.Trim().ToUpperInvariant() switch
    {
        "TL" or "TRY" or "₺" => "TRY",
        "USD" or "$" => "USD",
        "EUR" or "€" => "EUR",
        "GBP" or "£" => "GBP",
        _ => null,
    };

    /// <summary>Aynı dosyanın aynı hesaba ikinci kez aktarılmasını önlemek için işlem parmak izi (FR-FIN-02).</summary>
    public static string Fingerprint(int accountId, ParsedTransaction t)
    {
        var key = $"{accountId}|{t.Date:yyyy-MM-dd}|{TurkishDateParser.Fold(t.Description)}|{t.Amount.ToString("0.00", CultureInfo.InvariantCulture)}|{t.Currency}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }

    public static string FileHash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}

public static class Categorizer
{
    public static readonly string[] Categories = { "Market", "Eğitim", "Ulaşım", "Faturalar", "Eğlence", "Sağlık", "Giyim", "Restoran", "Diğer" };

    private static readonly (string Category, string[] Keywords)[] Rules =
    {
        ("Market", new[] { "migros", "bim", "a101", "sok", "carrefour", "market", "manav", "kasap" }),
        ("Eğitim", new[] { "okul", "kurs", "kitap", "udemy", "kolej", "universite", "egitim", "dershane", "coursera" }),
        ("Ulaşım", new[] { "akaryakit", "benzin", "shell", "opet", "bp ", "taksi", "uber", "bilet", "metro", "otobus", "ucak", "thy", "pegasus", "otopark" }),
        ("Faturalar", new[] { "elektrik", "dogalgaz", "su faturasi", "turkcell", "vodafone", "telekom", "internet", "fatura" }),
        ("Eğlence", new[] { "netflix", "spotify", "sinema", "youtube", "disney", "video", "oyun", "steam", "blutv", "exxen" }),
        ("Sağlık", new[] { "eczane", "hastane", "klinik", "doktor", "saglik" }),
        ("Giyim", new[] { "zara", "lcw", "koton", "mavi", "giyim", "ayakkabi", "h&m" }),
        ("Restoran", new[] { "restoran", "cafe", "kafe", "starbucks", "yemek", "lokanta", "burger", "pizza", "kahve" }),
    };

    public static string Suggest(string description)
    {
        var f = TurkishDateParser.Fold(description);
        foreach (var (cat, kws) in Rules)
            if (kws.Any(k => f.Contains(k))) return cat;
        return "Diğer";
    }
}

public sealed record MoneyTotal(string Currency, decimal Spending, decimal Refunds)
{
    public decimal Net => Spending - Refunds;
}

public sealed record SpendTx(DateOnly Date, string Description, decimal Amount, string Currency, string Category);

public static class FinanceCalc
{
    /// <summary>Ay için harcama ve iadeleri ayrı gösterir; net harcama para birimi bazında (FR-FIN-04).</summary>
    public static IReadOnlyList<MoneyTotal> MonthlyTotals(IEnumerable<SpendTx> txs, int year, int month) =>
        txs.Where(t => t.Date.Year == year && t.Date.Month == month)
           .GroupBy(t => t.Currency)
           .Select(g => new MoneyTotal(g.Key,
               g.Where(t => t.Amount > 0).Sum(t => t.Amount),
               g.Where(t => t.Amount < 0).Sum(t => -t.Amount)))
           .OrderBy(m => m.Currency == "TRY" ? 0 : 1).ThenBy(m => m.Currency)
           .ToList();

    public static IReadOnlyDictionary<string, decimal> NetByCategory(IEnumerable<SpendTx> txs, int year, int month, string currency = "TRY") =>
        txs.Where(t => t.Date.Year == year && t.Date.Month == month && t.Currency == currency)
           .GroupBy(t => t.Category).ToDictionary(g => g.Key, g => g.Sum(t => t.Amount));

    /// <summary>Bütçe aşımı: net kategori harcaması limiti aşarsa fark döner (FR-FIN-07).</summary>
    public static decimal? Overrun(decimal limit, decimal netCategorySpending) =>
        netCategorySpending > limit ? netCategorySpending - limit : null;

    public sealed record SubscriptionSuggestion(string Provider, decimal Amount, string Currency, IReadOnlyList<SpendTx> Transactions, bool AmountAnomaly);

    /// <summary>
    /// Aynı sağlayıcıdan üç ardışık aylık dönemde görülen ödemeleri olası üyelik olarak önerir (FR-FIN-05).
    /// Tutarı son dönemde değişen ödemeler anomali olarak işaretlenir.
    /// </summary>
    public static IReadOnlyList<SubscriptionSuggestion> DetectSubscriptions(IEnumerable<SpendTx> txs)
    {
        var result = new List<SubscriptionSuggestion>();
        foreach (var g in txs.Where(t => t.Amount > 0).GroupBy(t => (Key: ProviderKey(t.Description), t.Currency)))
        {
            if (string.IsNullOrEmpty(g.Key.Key)) continue;
            var months = g.Select(t => t.Date.Year * 12 + t.Date.Month).Distinct().OrderBy(x => x).ToList();
            var run = LongestConsecutiveRunEnding(months);
            if (run.Count < 3) continue;
            var lastThree = g.Where(t => run.TakeLast(3).Contains(t.Date.Year * 12 + t.Date.Month))
                             .OrderBy(t => t.Date).ToList();
            var amounts = lastThree.Select(t => t.Amount).Distinct().ToList();
            var anomaly = amounts.Count > 1;
            result.Add(new SubscriptionSuggestion(
                CleanProviderName(lastThree[^1].Description), lastThree[^1].Amount, g.Key.Currency, lastThree, anomaly));
        }
        return result;
    }

    private static List<int> LongestConsecutiveRunEnding(List<int> months)
    {
        var best = new List<int>();
        var cur = new List<int>();
        foreach (var m in months)
        {
            if (cur.Count > 0 && m == cur[^1] + 1) cur.Add(m); else cur = new List<int> { m };
            if (cur.Count >= best.Count) best = new List<int>(cur);
        }
        return best;
    }

    /// <summary>Sağlayıcı anahtarı: rakamlar, tarih ve referans kodları atılmış sade ad.</summary>
    public static string ProviderKey(string description)
    {
        var f = TurkishDateParser.Fold(description);
        f = Regex.Replace(f, @"[\d*#/\\\-_.]+", " ");
        f = Regex.Replace(f, @"\s+", " ").Trim();
        return string.Join(' ', f.Split(' ').Take(3));
    }

    public static string CleanProviderName(string description) =>
        Regex.Replace(description, @"[\d*#]+", "").Trim();
}
