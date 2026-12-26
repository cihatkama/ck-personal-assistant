using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MyLifeHub.Web.Data;

namespace MyLifeHub.Web.Pages.Knowledge;

public class PreviewModel : AppPage
{
    [BindProperty(SupportsGet = true)] public int? Item { get; set; }
    [BindProperty(Name = "file", SupportsGet = true)] public int? FileId { get; set; }
    [BindProperty(Name = "page", SupportsGet = true)] public int PageNo { get; set; } = 1;

    public KnowledgeItem? Record { get; set; }
    public KnowledgeFile? Source { get; set; }
    public bool Unavailable { get; set; }
    public string PageText { get; set; } = "";
    public int PageCount { get; set; } = 1;

    public async Task OnGetAsync()
    {
        if (Item is { } i) Record = await Db.Knowledge.FirstOrDefaultAsync(k => k.Id == i);
        if (FileId is { } f) Source = await Db.KnowledgeFiles.FirstOrDefaultAsync(x => x.Id == f && (Item == null || x.ItemId == Item));
        // Silinmiş ya da erişilemeyen kaynak: önizleme yerine açıklama gösterilir (FR-BIL-07)
        Unavailable = Record is null || (FileId is not null && Source is null);
        if (Source is not null)
        {
            var pages = Source.PagesText.Split('\f');
            PageCount = Math.Max(1, pages.Length);
            PageNo = Math.Clamp(PageNo, 1, PageCount);
            PageText = pages.Length >= PageNo ? pages[PageNo - 1] : Source.ExtractedText;
        }
    }
}
