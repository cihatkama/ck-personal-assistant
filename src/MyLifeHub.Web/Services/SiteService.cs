using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MyLifeHub.Web.Data;
using MyLifeHub.Web.Domain;

namespace MyLifeHub.Web.Services;

public sealed record PublicWork(string Title, string Summary, string Date, string Link);

public sealed record PublicProfile(
    string FullName, string Title, string Bio,
    List<string> Education, List<string> Experience, List<string> Skills,
    List<PublicWork> Works, bool ContactOpen, string Email, string Phone, string Address);

public sealed record SiteView(PublicProfile Profile, int VersionNumber, DateTime PublishedUtc);

public sealed class SiteService
{
    private readonly AppDb _db;
    private readonly UserContext _uc;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public SiteService(AppDb db, UserContext uc) { _db = db; _uc = uc; }

    public async Task<Profile> EnsureProfile()
    {
        var p = await _db.Profiles.FirstOrDefaultAsync();
        if (p is null)
        {
            var user = await _db.Users.FirstAsync(u => u.Id == _db.CurrentUserId);
            p = new Profile { FullName = user.DisplayName, Email = user.Email };
            _db.Profiles.Add(p);
            await _db.SaveChangesAsync();
        }
        return p;
    }

    public async Task<SiteState> EnsureState()
    {
        var s = await _db.SiteStates.FirstOrDefaultAsync();
        if (s is null)
        {
            var user = await _db.Users.FirstAsync(u => u.Id == _db.CurrentUserId);
            var baseSlug = Slugify(user.DisplayName);
            var slug = baseSlug;
            var n = 1;
            while (await _db.SiteStates.IgnoreQueryFilters().AnyAsync(x => x.Slug == slug)) slug = $"{baseSlug}-{++n}";
            s = new SiteState { Slug = slug };
            _db.SiteStates.Add(s);
            await _db.SaveChangesAsync();
        }
        return s;
    }

    public static string Slugify(string name)
    {
        var f = TurkishDateParser.Fold(name);
        var s = System.Text.RegularExpressions.Regex.Replace(f, @"[^a-z0-9]+", "-").Trim('-');
        return s.Length == 0 ? "profil" : s;
    }

    /// <summary>FR-WEB-01: CV'den çıkarılan alanları taslağa yazar. CV'de bulunmayan alan boş kalır.</summary>
    public async Task<(ParsedCv Cv, string? Error)> ImportCv(string fileName, byte[] bytes)
    {
        var check = UploadValidator.Check(fileName, bytes, "pdf", "docx");
        if (!check.Ok) return (new ParsedCv(), check.Error);

        var text = check.Kind == "pdf" ? string.Join("\n", PdfTools.ExtractPages(bytes)) : DocxTools.ExtractText(bytes);
        if (string.IsNullOrWhiteSpace(text))
            return (new ParsedCv(), "CV'de okunabilir metin katmanı bulunamadı. Metin katmanlı PDF veya DOCX yükleyin.");

        var cv = CvParser.Parse(text);
        var doc = new CvDocument
        {
            FileName = fileName, ContentType = check.Kind == "pdf" ? "application/pdf" : "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            Bytes = bytes, ExtractedText = text,
        };
        _db.CvDocuments.Add(doc);
        await _db.SaveChangesAsync();

        var p = await EnsureProfile();
        p.FullName = cv.FullName;
        p.Title = cv.Title;
        p.Bio = cv.Bio;
        p.Education = string.Join("\n", cv.Education);
        p.Experience = string.Join("\n", cv.Experience);
        p.Skills = string.Join(", ", cv.Skills);
        p.Email = cv.Email;
        p.Phone = cv.Phone;
        p.HomeAddress = ""; // CV'de bulunmayan alan boş kalır
        p.SourceCvId = doc.Id;
        p.UpdatedUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return (cv, null);
    }

    // ---------- Site güncelleme önerileri (FR-WEB-03) ----------

    public async Task<int> RefreshSuggestions()
    {
        var existing = (await _db.SiteSuggestions.ToListAsync()).Select(s => s.SourceKnowledgeItemId).ToHashSet();
        var items = await _db.Knowledge.Where(k => k.Shareable).ToListAsync();
        var added = 0;
        foreach (var k in items.Where(k => !existing.Contains(k.Id)))
        {
            var when = Fmt.Range(k.StartDate, k.EndDate);
            var text = string.Join(" ", new[]
            {
                $"{k.Title} etkinliğine {(k.Kind == KnowledgeKind.Activity ? "katıldım" : "ilişkin kayıt")}",
                string.IsNullOrWhiteSpace(when) ? "" : $"({when}{(string.IsNullOrWhiteSpace(k.Place) ? "" : ", " + k.Place)})",
                ".", k.Summary,
            }.Where(s => !string.IsNullOrWhiteSpace(s))).Replace(" .", ".");
            _db.SiteSuggestions.Add(new SiteSuggestion
            {
                SourceKnowledgeItemId = k.Id, SourceTitle = k.Title, Title = k.Title, Text = text, Link = k.Url,
            });
            added++;
        }
        if (added > 0) await _db.SaveChangesAsync();
        return added;
    }

    public async Task ApplySuggestion(int id, string title, string text, string link)
    {
        var s = await _db.SiteSuggestions.FirstOrDefaultAsync(x => x.Id == id);
        if (s is null || s.Status != SuggestionStatus.Pending) return;
        var src = await _db.Knowledge.FirstOrDefaultAsync(k => k.Id == s.SourceKnowledgeItemId);
        _db.SiteWorks.Add(new SiteWork
        {
            Title = title, Summary = text, Link = link, Selected = true,
            Date = src is null ? "" : Fmt.Range(src.StartDate, src.EndDate),
            SourceKnowledgeItemId = s.SourceKnowledgeItemId,
        });
        s.Status = SuggestionStatus.Applied;
        await _db.SaveChangesAsync();
    }

    // ---------- Yayın (FR-WEB-04, 06, 07; NFR-BUT-01) ----------

    public async Task<PublicProfile> BuildDraftSnapshot()
    {
        var p = await EnsureProfile();
        var works = await _db.SiteWorks.Where(w => w.Selected).ToListAsync();
        static List<string> Lines(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        return new PublicProfile(
            p.FullName, p.Title, p.Bio, Lines(p.Education), Lines(p.Experience),
            p.Skills.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
            works.Select(w => new PublicWork(w.Title, w.Summary, w.Date, w.Link)).ToList(),
            p.ContactSectionOpen,
            p.ContactSectionOpen ? p.Email : "",
            p.ContactSectionOpen && p.PublishPhoneAndAddress ? p.Phone : "",
            p.ContactSectionOpen && p.PublishPhoneAndAddress ? p.HomeAddress : "");
    }

    /// <summary>Kullanıcının açık onayıyla önizlenen sürümü yayımlar. Aynı anahtarla tekrar gelen istek yeni sürüm üretmez.</summary>
    public async Task<PublishedVersion> Publish(string idempotencyKey)
    {
        var existing = await _db.PublishedVersions.FirstOrDefaultAsync(v => v.IdempotencyKey == idempotencyKey);
        var state = await EnsureState();
        if (existing is not null)
        {
            state.LiveVersionId = existing.Id; // tekrar iletimde çoğaltma yok
            await _db.SaveChangesAsync();
            return existing;
        }

        await using var tx = await _db.Database.BeginTransactionAsync();
        var snapshot = await BuildDraftSnapshot();
        var number = (await _db.PublishedVersions.Select(v => (int?)v.Number).MaxAsync() ?? 0) + 1;
        var v = new PublishedVersion
        {
            Number = number, IdempotencyKey = idempotencyKey,
            SnapshotJson = JsonSerializer.Serialize(snapshot, Json),
            PublicCvText = BuildPublicCvText(snapshot),
        };
        _db.PublishedVersions.Add(v);
        await _db.SaveChangesAsync();
        state.LiveVersionId = v.Id;
        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        return v;
    }

    public async Task Unpublish()
    {
        var s = await EnsureState();
        s.LiveVersionId = null;
        await _db.SaveChangesAsync();
    }

    public async Task Republish(int versionId)
    {
        var v = await _db.PublishedVersions.FirstOrDefaultAsync(x => x.Id == versionId);
        if (v is null) return;
        var s = await EnsureState();
        s.LiveVersionId = v.Id;
        await _db.SaveChangesAsync();
    }

    public static PublicProfile? ReadSnapshot(PublishedVersion v) =>
        JsonSerializer.Deserialize<PublicProfile>(v.SnapshotJson, Json);

    public static string BuildPublicCvText(PublicProfile p) =>
        string.Join("\n", new[] { p.FullName, p.Title, p.Bio }.Where(x => x.Length > 0));

    public static byte[] BuildPublicCvDocx(PublicProfile p)
    {
        var contact = new List<string>();
        if (p.ContactOpen && p.Email.Length > 0) contact.Add($"E-posta: {p.Email}");
        if (p.Phone.Length > 0) contact.Add($"Telefon: {p.Phone}");
        if (p.Address.Length > 0) contact.Add($"Adres: {p.Address}");
        return DocxTools.Create(p.FullName, new (string, IEnumerable<string>)[]
        {
            ("Özet", new[] { p.Bio }),
            ("Eğitim", p.Education),
            ("Deneyim", p.Experience),
            ("Yetkinlikler", new[] { string.Join(", ", p.Skills) }),
            ("Seçili çalışmalar", p.Works.Select(w => $"{w.Title} {w.Date}".Trim())),
            ("İletişim", contact),
        }, p.Title);
    }

    /// <summary>Anonim ziyaretçi için yalnızca yayımlanmış sürüm döner; taslak asla görünmez (NFR-GUV-01).</summary>
    public async Task<(SiteView? View, PublishedVersion? Version)> GetLive(string slug)
    {
        var state = await _db.SiteStates.IgnoreQueryFilters().FirstOrDefaultAsync(s => s.Slug == slug);
        if (state?.LiveVersionId is not { } vid) return (null, null);
        var v = await _db.PublishedVersions.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == vid && x.UserId == state.UserId);
        if (v is null) return (null, null);
        var snap = ReadSnapshot(v);
        return snap is null ? (null, null) : (new SiteView(snap, v.Number, v.PublishedUtc), v);
    }
}
