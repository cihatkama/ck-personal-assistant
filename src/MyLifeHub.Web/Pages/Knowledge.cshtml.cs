using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MyLifeHub.Web.Data;
using MyLifeHub.Web.Domain;
using MyLifeHub.Web.Services;

namespace MyLifeHub.Web.Pages;

public class KnowledgeModel : AppPage
{
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public int? Pick { get; set; }
    [BindProperty(SupportsGet = true)] public string Kind { get; set; } = "";       // activity|document|note|link|fav
    [BindProperty(SupportsGet = true)] public string Collection { get; set; } = "";
    [BindProperty(SupportsGet = true)] public DateOnly? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? To { get; set; }
    [BindProperty(SupportsGet = true)] public int? Item { get; set; }
    [BindProperty(SupportsGet = true)] public bool New { get; set; }
    [BindProperty(SupportsGet = true)] public int? Edit { get; set; }

    public AskResult? Answer { get; set; }
    public List<KnowledgeItem> Items { get; set; } = new();
    public List<(string Name, int Count)> Collections { get; set; } = new();
    public KnowledgeItem? Selected { get; set; }
    public List<KnowledgeFile> SelectedFiles { get; set; } = new();
    public CalendarEvent? LinkedEvent { get; set; }
    public Person? LinkedPerson { get; set; }
    public KnowledgeItem? Parent { get; set; }
    public List<KnowledgeItem> Children { get; set; } = new();
    public List<Person> People { get; set; } = new();
    public List<CalendarEvent> RecentEvents { get; set; } = new();
    public List<KnowledgeItem> Activities { get; set; } = new();
    public KnowledgeItem? Form { get; set; }

    public async Task OnGetAsync()
    {
        var all = await Db.Knowledge.OrderByDescending(k => k.StartDate).ThenByDescending(k => k.Id).ToListAsync();
        Collections = all.Where(k => k.Collection != "").GroupBy(k => k.Collection).Select(g => (g.Key, g.Count())).OrderByDescending(c => c.Item2).ToList();
        IEnumerable<KnowledgeItem> q = all;
        if (Kind == "fav") q = q.Where(k => k.Favorite);
        else if (Enum.TryParse<KnowledgeKind>(Kind, true, out var kk)) q = q.Where(k => k.Kind == kk);
        if (Collection != "") q = q.Where(k => k.Collection == Collection);
        if (From is { } f) q = q.Where(k => (k.EndDate ?? k.StartDate) >= f);
        if (To is { } t) q = q.Where(k => k.StartDate <= t);
        Items = q.ToList();

        if (!string.IsNullOrWhiteSpace(Q)) Answer = await Knowledge.Ask(Q, Pick);

        People = await Db.People.Where(p => !p.Archived).OrderBy(p => p.Name).ToListAsync();
        RecentEvents = await Db.Events.OrderByDescending(e => e.StartUtc).Take(40).ToListAsync();
        Activities = all.Where(k => k.Kind == KnowledgeKind.Activity).ToList();

        var id = Item ?? Answer?.Item?.Id;
        if (id is { } sid) await LoadSelected(sid);
        if (New) Form = new KnowledgeItem { Kind = KnowledgeKind.Activity };
        if (Edit is { } eid) Form = all.FirstOrDefault(k => k.Id == eid);
    }

    private async Task LoadSelected(int id)
    {
        Selected = await Db.Knowledge.FirstOrDefaultAsync(k => k.Id == id);
        if (Selected is null) return;
        SelectedFiles = await Db.KnowledgeFiles.Where(f => f.ItemId == id).ToListAsync();
        if (Selected.EventId is { } eid) LinkedEvent = await Db.Events.FirstOrDefaultAsync(e => e.Id == eid);
        if (Selected.PersonId is { } pid) LinkedPerson = await Db.People.FirstOrDefaultAsync(p => p.Id == pid);
        if (Selected.ParentItemId is { } par) Parent = await Db.Knowledge.FirstOrDefaultAsync(k => k.Id == par);
        Children = await Db.Knowledge.Where(k => k.ParentItemId == id).ToListAsync();
    }

    // FR-BIL-01, 02
    public async Task<IActionResult> OnPostSaveAsync(int? id, string kind, string title, string? summary, string? body, DateOnly? start, DateOnly? end,
        string? place, string? collection, string? url, bool shareable, int? eventId, int? personId, int? parentId, IFormFile? file, bool ocr)
    {
        if (string.IsNullOrWhiteSpace(title)) return Back("/Knowledge?new=true", "Başlık gerekli.", "err");
        if (start is not null && end is not null && end < start) return Back(id is null ? "/Knowledge?new=true" : $"/Knowledge?edit={id}", "Bitiş tarihi başlangıçtan önce olamaz.", "err");
        var k = id is null ? Db.Knowledge.Add(new KnowledgeItem()).Entity : await Db.Knowledge.FirstOrDefaultAsync(x => x.Id == id);
        if (k is null) return Back("/Knowledge", "Kayıt bulunamadı.", "err");

        // İlişkiler yalnızca kullanıcının kendi kayıtlarına bağlanabilir (global filtre bu sorguları süzer).
        if (eventId is { } e && !await Db.Events.AnyAsync(x => x.Id == e)) eventId = null;
        if (personId is { } p && !await Db.People.AnyAsync(x => x.Id == p)) personId = null;
        if (parentId is { } pa && (pa == k.Id || !await Db.Knowledge.AnyAsync(x => x.Id == pa))) parentId = null;

        k.Kind = Enum.TryParse<KnowledgeKind>(kind, true, out var kk) ? kk : KnowledgeKind.Note;
        k.Title = title.Trim(); k.Summary = summary ?? ""; k.Body = body ?? ""; k.StartDate = start; k.EndDate = end ?? start;
        k.Place = place ?? ""; k.Collection = (collection ?? "").Trim(); k.Url = url ?? ""; k.Shareable = shareable;
        k.EventId = eventId; k.PersonId = personId; k.ParentItemId = parentId;
        await Db.SaveChangesAsync();

        string? warn = null;
        if (file is not null && file.Length > 0)
        {
            using var ms = new MemoryStream(); await file.CopyToAsync(ms);
            var bytes = ms.ToArray();
            var check = UploadValidator.Check(file.FileName, bytes, "pdf", "docx", "txt", "png", "jpg");
            if (!check.Ok) warn = check.Error;
            else
            {
                var f = await Knowledge.AttachFile(k, file.FileName, check.Kind!, bytes, ocr, file.ContentType);
                if (check.Kind is "png" or "jpg" && !f.FromOcr)
                    warn = ocr ? "OCR uygulanamadı (yapay zekâ sağlayıcısı kullanılamıyor); görsel metin olmadan kaydedildi." : "Görsel kaydedildi; OCR için onay kutusunu işaretleyin.";
            }
        }
        await Knowledge.Reindex(k);
        return Back($"/Knowledge?item={k.Id}", warn ?? "Kayıt kaydedildi.", warn is null ? "ok" : "warn");
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        await Knowledge.Delete(id);
        return Back("/Knowledge", "Kayıt silindi; arama dizininden de çıkarıldı.");
    }

    public async Task<IActionResult> OnPostDeleteFileAsync(int id, int itemId)
    {
        var f = await Db.KnowledgeFiles.FirstOrDefaultAsync(x => x.Id == id);
        if (f is not null) { Db.KnowledgeFiles.Remove(f); await Db.SaveChangesAsync(); }
        var k = await Db.Knowledge.FirstOrDefaultAsync(x => x.Id == itemId);
        if (k is not null) await Knowledge.Reindex(k);
        return Back($"/Knowledge?item={itemId}", "Belge silindi.");
    }

    // FR-BIL-03: favori durumu veritabanında saklanır
    public async Task<IActionResult> OnPostFavAsync(int id, string? returnUrl)
    {
        var k = await Db.Knowledge.FirstOrDefaultAsync(x => x.Id == id);
        if (k is not null) { k.Favorite = !k.Favorite; await Db.SaveChangesAsync(); }
        return LocalRedirect(Url.IsLocalUrl(returnUrl) ? returnUrl! : "/Knowledge");
    }

    public string FilterUrl(string? kind = null, string? collection = null) =>
        $"/Knowledge?kind={kind ?? Kind}&collection={Uri.EscapeDataString(collection ?? Collection)}" +
        (From is { } f ? $"&from={f:yyyy-MM-dd}" : "") + (To is { } t ? $"&to={t:yyyy-MM-dd}" : "") + "#kayitlar";
}
