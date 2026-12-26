using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MyLifeHub.Web.Data;
using MyLifeHub.Web.Domain;
using MyLifeHub.Web.Services;

namespace MyLifeHub.Web.Pages;

public class SiteModel : AppPage
{
    [BindProperty(SupportsGet = true)] public int? V { get; set; }   // önizlenen eski sürüm

    public Profile Profile { get; set; } = new();
    public PublicProfile Draft { get; set; } = null!;
    public PublicProfile? VersionPreview { get; set; }
    public PublishedVersion? PreviewVersion { get; set; }
    public SiteState State { get; set; } = new();
    public List<SiteWork> Works { get; set; } = new();
    public List<SiteSuggestion> Suggestions { get; set; } = new();
    public List<PublishedVersion> Versions { get; set; } = new();
    public CvDocument? Cv { get; set; }
    public string PublishKey { get; set; } = Guid.NewGuid().ToString("N");

    public async Task OnGetAsync()
    {
        await Site.RefreshSuggestions();
        Profile = await Site.EnsureProfile();
        State = await Site.EnsureState();
        Works = await Db.SiteWorks.OrderBy(w => w.Id).ToListAsync();
        Suggestions = await Db.SiteSuggestions.Where(s => s.Status == SuggestionStatus.Pending).ToListAsync();
        Versions = await Db.PublishedVersions.OrderByDescending(v => v.Number).ToListAsync();
        Cv = Profile.SourceCvId is { } id ? await Db.CvDocuments.FirstOrDefaultAsync(c => c.Id == id) : null;
        Draft = await Site.BuildDraftSnapshot();
        if (V is { } vid)
        {
            PreviewVersion = Versions.FirstOrDefault(v => v.Id == vid);
            if (PreviewVersion is not null) VersionPreview = SiteService.ReadSnapshot(PreviewVersion);
        }
    }

    public async Task<IActionResult> OnPostUploadCvAsync(IFormFile? file)
    {
        if (file is null) return Back("/Site", "CV dosyası seçin.", "err");
        using var ms = new MemoryStream(); await file.CopyToAsync(ms);
        var (cv, err) = await Site.ImportCv(file.FileName, ms.ToArray());
        return err is not null ? Back("/Site", err, "err") : Back("/Site", $"CV okundu; alanlar düzenlenebilir taslağa aktarıldı. Kaynak: {file.FileName}. CV’de bulunmayan alanlar boş bırakıldı.");
    }

    public async Task<IActionResult> OnPostSampleCvAsync()
    {
        var (cv, err) = await Site.ImportCv("ornek-cv.docx", SampleFiles.SampleCvDocx());
        return err is not null ? Back("/Site", err, "err") : Back("/Site", "Örnek CV taslağa aktarıldı. Kaynak: ornek-cv.docx");
    }

    public async Task<IActionResult> OnPostSaveProfileAsync(string fullName, string title, string bio, string? education, string? experience, string? skills,
        string? email, string? phone, string? homeAddress, bool contactOpen, bool publishPrivate)
    {
        var p = await Site.EnsureProfile();
        p.FullName = (fullName ?? "").Trim(); p.Title = (title ?? "").Trim(); p.Bio = bio ?? "";
        p.Education = education ?? ""; p.Experience = experience ?? ""; p.Skills = skills ?? "";
        p.Email = email ?? ""; p.Phone = phone ?? ""; p.HomeAddress = homeAddress ?? "";
        p.ContactSectionOpen = contactOpen; p.PublishPhoneAndAddress = publishPrivate; p.UpdatedUtc = DateTime.UtcNow;
        await Db.SaveChangesAsync();
        return Back("/Site", "Taslak kaydedildi. Yayımlanana kadar ziyaretçi görünümü değişmez.");
    }

    public async Task<IActionResult> OnPostWorkAsync(int? id, string title, string? summary, string? date, string? link, bool selected)
    {
        if (string.IsNullOrWhiteSpace(title)) return Back("/Site#calismalar", "Başlık gerekli.", "err");
        var w = id is null ? Db.SiteWorks.Add(new SiteWork()).Entity : await Db.SiteWorks.FirstOrDefaultAsync(x => x.Id == id);
        if (w is null) return Back("/Site#calismalar", "Kayıt bulunamadı.", "err");
        w.Title = title.Trim(); w.Summary = summary ?? ""; w.Date = date ?? ""; w.Link = link ?? ""; w.Selected = selected;
        await Db.SaveChangesAsync();
        return Back("/Site#calismalar", "Çalışma kaydedildi.");
    }

    public async Task<IActionResult> OnPostDeleteWorkAsync(int id)
    {
        var w = await Db.SiteWorks.FirstOrDefaultAsync(x => x.Id == id);
        if (w is not null) { Db.SiteWorks.Remove(w); await Db.SaveChangesAsync(); }
        return Back("/Site#calismalar", "Çalışma silindi.");
    }

    public async Task<IActionResult> OnPostApplyAsync(int id, string title, string text, string? link)
    {
        await Site.ApplySuggestion(id, title, text, link ?? "");
        return Back("/Site#calismalar", "Öneri taslağa eklendi. Yayımlamak için önizleyip onaylayın.");
    }

    public async Task<IActionResult> OnPostDismissAsync(int id)
    {
        var s = await Db.SiteSuggestions.FirstOrDefaultAsync(x => x.Id == id);
        if (s is not null) { s.Status = SuggestionStatus.Dismissed; await Db.SaveChangesAsync(); }
        return Back("/Site", "Öneri kapatıldı.");
    }

    // FR-WEB-04: yayın yalnızca açık onayla
    public async Task<IActionResult> OnPostPublishAsync(string key, bool confirm)
    {
        if (!confirm) return Back("/Site#yayin", "Yayımlamak için önizlemeyi onaylamanız gerekir.", "err");
        var v = await Site.Publish(string.IsNullOrWhiteSpace(key) ? Guid.NewGuid().ToString("N") : key);
        return Back("/Site#yayin", $"Sürüm {v.Number} yayımlandı. Ziyaretçiler artık onayladığınız bu sürümü görür.");
    }

    public async Task<IActionResult> OnPostUnpublishAsync()
    {
        await Site.Unpublish();
        return Back("/Site#yayin", "Site yayından kaldırıldı; site ve yayıma özel CV bağlantısı yeni ziyaretçi isteklerine kapalı.", "warn");
    }

    public async Task<IActionResult> OnPostRepublishAsync(int versionId, bool confirm)
    {
        if (!confirm) return Back($"/Site?v={versionId}#yayin", "Yeniden yayımlamak için onay kutusunu işaretleyin.", "err");
        await Site.Republish(versionId);
        return Back("/Site#yayin", "Seçilen önceki sürüm yeniden yayımlandı.");
    }
}
