using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MyLifeHub.Web.Data;
using MyLifeHub.Web.Domain;

namespace MyLifeHub.Web.Services;

public enum AskStatus { Exact, Multiple, None }

public sealed record SourceRef(int ItemId, string ItemTitle, int? FileId, string? FileName, string DocType, int? Page, string Excerpt);

public sealed record AskCandidate(KnowledgeItem Item, int Score);

public sealed class AskResult
{
    public AskStatus Status { get; init; }
    public string Question { get; init; } = "";
    public DateRange? Range { get; init; }
    public string Message { get; init; } = "";
    public string? Answer { get; init; }
    public KnowledgeItem? Item { get; init; }
    public SourceRef? Source { get; init; }
    public List<KnowledgeItem> Options { get; init; } = new();
}

public sealed class KnowledgeService
{
    private readonly AppDb _db;
    private readonly UserContext _uc;
    private readonly IAiClient _ai;

    public KnowledgeService(AppDb db, UserContext uc, IAiClient ai) { _db = db; _uc = uc; _ai = ai; }

    private static readonly HashSet<string> Stop = new()
    {
        "gecen", "yaz", "kis", "yil", "ay", "hafta", "bahar", "ilkbahar", "sonbahar", "gittigim", "gittim", "gittik", "gittigimiz",
        "adi", "neydi", "ne", "nerede", "nerde", "nereye", "hangi", "kimdi", "zamandi", "zaman", "ne zaman", "var", "mi", "mu", "mı", "kac", "bana", "goster",
        "bul", "icin", "ile", "ve", "bir", "bu", "su", "olan", "olarak", "ama", "da", "de", "den", "dan", "benim", "bende", "arsivde", "kayit", "kaydi",
        "idi", "miydi", "muydu", "kaldigim", "kaldim", "yaptigim", "yaptim", "yaptik", "gordum", "gorusme", "neredeydi", "ismi", "isim",
    };

    public static string BuildSearchText(KnowledgeItem k, IEnumerable<KnowledgeFile> files) =>
        TurkishDateParser.Fold(string.Join(" ", new[] { k.Title, k.Summary, k.Body, k.Place, k.Collection, k.Url }
            .Concat(files.Select(f => f.FileName + " " + f.ExtractedText))));

    public async Task Reindex(KnowledgeItem k)
    {
        var files = await _db.KnowledgeFiles.Where(f => f.ItemId == k.Id).ToListAsync();
        k.SearchText = BuildSearchText(k, files);
        await _db.SaveChangesAsync();
    }

    /// <summary>FR-BIL-01: kayıt silindiğinde dosyaları ve arama dizini satırıyla birlikte hemen kalkar (NFR-GIZ-02).</summary>
    public async Task Delete(int itemId)
    {
        var item = await _db.Knowledge.FirstOrDefaultAsync(k => k.Id == itemId);
        if (item is null) return;
        var children = await _db.Knowledge.Where(k => k.ParentItemId == itemId).ToListAsync();
        foreach (var c in children) c.ParentItemId = null;
        _db.KnowledgeFiles.RemoveRange(await _db.KnowledgeFiles.Where(f => f.ItemId == itemId).ToListAsync());
        _db.Knowledge.Remove(item);
        await _db.SaveChangesAsync();
    }

    public async Task<KnowledgeFile> AttachFile(KnowledgeItem item, string fileName, string kind, byte[] bytes, bool allowOcr, string contentType)
    {
        var f = new KnowledgeFile { ItemId = item.Id, FileName = fileName, ContentType = contentType, Bytes = bytes };
        switch (kind)
        {
            case "pdf":
                var pages = PdfTools.ExtractPages(bytes);
                f.PagesText = string.Join("\f", pages);
                f.ExtractedText = string.Join("\n", pages);
                break;
            case "docx": f.ExtractedText = DocxTools.ExtractText(bytes); f.PagesText = f.ExtractedText; break;
            case "txt": f.ExtractedText = System.Text.Encoding.UTF8.GetString(bytes); f.PagesText = f.ExtractedText; break;
            case "png" or "jpg" when allowOcr:
                var r = await _ai.OcrAsync(bytes, kind == "png" ? "image/png" : "image/jpeg");
                if (r.Ok) { f.ExtractedText = r.Text; f.PagesText = r.Text; f.FromOcr = true; }
                break;
        }
        _db.KnowledgeFiles.Add(f);
        await _db.SaveChangesAsync();
        await Reindex(item);
        return f;
    }

    // ---------- Doğal dil sorgu (FR-BIL-04..07) ----------

    public static List<string> Tokens(string question)
    {
        var folded = TurkishDateParser.Fold(question);
        folded = Regex.Replace(folded, @"'\w+", " "); // Deniz'in -> Deniz
        var words = Regex.Matches(folded, @"[a-z0-9]+").Select(m => m.Value);
        return words.Where(w => !Stop.Contains(w) && !Regex.IsMatch(w, @"^20\d{2}$") && w.Length > 1)
                    .Where(w => !TurkishDateParser.Fold("ocak subat mart nisan mayis haziran temmuz agustos eylul ekim kasim aralik").Split(' ').Contains(w))
                    .Where(w => !Regex.IsMatch(w, @"[dt][iu]g[iu]m(iz)?$")) // "gittiğim", "yediğim" gibi fiilimsiler
                    .Distinct().ToList();
    }

    /// <summary>Basit Türkçe ek toleransı: "otelin" ~ "otel", "sunumum" ~ "sunum".</summary>
    public static bool Matches(string haystackFolded, string token)
    {
        if (token.Length <= 3) return Regex.IsMatch(haystackFolded, $@"\b{Regex.Escape(token)}\b");
        for (var len = token.Length; len >= Math.Max(4, token.Length - 3); len--)
            if (haystackFolded.Contains(token[..len])) return true;
        return false;
    }

    private static (DateOnly Start, DateOnly End)? ItemSpan(KnowledgeItem k) =>
        k.StartDate is { } s ? (s, k.EndDate ?? s) : null;

    public async Task<AskResult> Ask(string question, int? pickItemId = null)
    {
        var today = _uc.Today;
        var range = TurkishDateParser.ResolveRange(question, today);
        var tokens = Tokens(question);

        var all = await _db.Knowledge.ToListAsync();

        if (pickItemId is { } pid && all.FirstOrDefault(k => k.Id == pid) is { } picked)
            return await Compose(question, range, tokens, picked);

        IEnumerable<KnowledgeItem> pool = all;
        if (range is not null)
            pool = pool.Where(k => ItemSpan(k) is { } sp && sp.Start <= range.End && sp.End >= range.Start);

        var scored = pool.Select(k => new AskCandidate(k, tokens.Count(t => Matches(k.SearchText, t))))
                         // Soru sözcüklerinin en az yarısı eşleşmeli; tek sözcük tesadüfen eşleşirse kesin yanıt verilmez.
                         .Where(c => tokens.Count == 0 ? range is not null : c.Score >= Math.Max(1, (tokens.Count + 1) / 2))
                         .ToList();

        // Aynı aktiviteye bağlı belgeleri tek sonuç olarak topla (kök aktivite).
        var grouped = scored.GroupBy(c => c.Item.ParentItemId ?? c.Item.Id)
            .Select(g => new
            {
                Root = all.FirstOrDefault(k => k.Id == g.Key) ?? g.First().Item,
                Score = g.Max(c => c.Score),
            }).ToList();

        if (grouped.Count == 0)
            return new AskResult
            {
                Status = AskStatus.None, Question = question, Range = range,
                Message = range is null
                    ? "Arşivde bu soruya uyan kayıt bulunamadı."
                    : $"{range.Label} döneminde bu soruya uyan kayıt bulunamadı.",
            };

        var best = grouped.Max(g => g.Score);
        var top = grouped.Where(g => g.Score == best).Select(g => g.Root).OrderBy(k => k.StartDate).ToList();

        if (top.Count > 1)
            return new AskResult
            {
                Status = AskStatus.Multiple, Question = question, Range = range, Options = top,
                Message = "Birden fazla olası kayıt buldum. Hangisini kastettiğinizi seçin ya da ayırt edici bir bilgi ekleyin.",
            };

        return await Compose(question, range, tokens, top[0]);
    }

    private async Task<AskResult> Compose(string question, DateRange? range, List<string> tokens, KnowledgeItem item)
    {
        var related = await _db.Knowledge.Where(k => k.ParentItemId == item.Id || k.Id == item.Id).ToListAsync();
        var ids = related.Select(r => r.Id).ToList();
        var files = await _db.KnowledgeFiles.Where(f => ids.Contains(f.ItemId)).ToListAsync();

        var qf = TurkishDateParser.Fold(question);
        string? answer = null;
        SourceRef? source = null;

        // 1) Dosya metninden adlandırılmış varlık çıkar (ör. otel adı).
        foreach (var f in files)
        {
            var named = ExtractNamed(f.ExtractedText, tokens);
            if (named is null) continue;
            answer = named;
            var page = FindPage(f, named);
            source = new SourceRef(item.Id, item.Title, f.Id, f.FileName, DocTypeLabel(f), page, ExcerptAround(f.ExtractedText, named));
            break;
        }

        // 2) Soru türüne göre alan seç.
        if (answer is null)
        {
            if (Regex.IsMatch(qf, @"\bnerede\b|\bnerde\b")) answer = item.Place;
            else if (Regex.IsMatch(qf, @"ne zaman|\bzamandi\b|\btarih")) answer = Fmt.Range(item.StartDate, item.EndDate);
            if (string.IsNullOrWhiteSpace(answer)) answer = item.Title;
            var f0 = files.FirstOrDefault();
            source = f0 is null
                ? new SourceRef(item.Id, item.Title, null, null, KindLabel(item.Kind), null, string.IsNullOrWhiteSpace(item.Summary) ? item.Title : item.Summary)
                : new SourceRef(item.Id, item.Title, f0.Id, f0.FileName, DocTypeLabel(f0), 1, f0.ExtractedText.Length > 160 ? f0.ExtractedText[..160] : f0.ExtractedText);
        }

        return new AskResult
        {
            Status = AskStatus.Exact, Question = question, Range = range, Item = item, Answer = answer, Source = source,
            Message = "Arşivden yanıt",
        };
    }

    private static string KindLabel(KnowledgeKind k) => k switch
    {
        KnowledgeKind.Activity => "Aktivite kaydı", KnowledgeKind.Document => "Belge", KnowledgeKind.Note => "Not", _ => "Bağlantı",
    };

    private static string DocTypeLabel(KnowledgeFile f) =>
        (f.FromOcr ? "Taranmış belge (OCR)" : Path.GetExtension(f.FileName).ToLowerInvariant() switch
        {
            ".pdf" => "PDF belgesi", ".docx" => "Word belgesi", ".png" or ".jpg" or ".jpeg" => "Görsel", _ => "Metin belgesi",
        });

    /// <summary>"Mavi Zeytin Butik Otel" gibi büyük harfle başlayan ad öbeğini, soru kelimesi çevresinden çıkarır.</summary>
    public static string? ExtractNamed(string text, List<string> tokens)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        foreach (var t in tokens)
        {
            var stem = t.Length > 4 ? t[..4] : t;
            var rx = new Regex($@"((?:\p{{Lu}}[\p{{L}}']+[ \t]+){{1,4}}\p{{L}}*(?i:{Regex.Escape(stem)})\p{{L}}*)", RegexOptions.CultureInvariant);
            foreach (Match m in rx.Matches(text))
            {
                var phrase = m.Value.Trim();
                // En az iki kelime ve ilk kelime büyük harfli olmalı
                if (phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 2 && char.IsUpper(phrase[0]))
                    return Regex.Replace(phrase, @"\s+", " ");
            }
        }
        return null;
    }

    private static int? FindPage(KnowledgeFile f, string phrase)
    {
        var pages = f.PagesText.Split('\f');
        for (var i = 0; i < pages.Length; i++)
            if (pages[i].Contains(phrase, StringComparison.OrdinalIgnoreCase)) return i + 1;
        return pages.Length > 0 ? 1 : null;
    }

    private static string ExcerptAround(string text, string phrase)
    {
        var i = text.IndexOf(phrase, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return text.Length > 160 ? text[..160] : text;
        var s = Math.Max(0, i - 50);
        var e = Math.Min(text.Length, i + phrase.Length + 70);
        return (s > 0 ? "…" : "") + text[s..e].Replace('\n', ' ') + (e < text.Length ? "…" : "");
    }
}
