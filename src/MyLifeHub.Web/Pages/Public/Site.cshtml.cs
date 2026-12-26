using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MyLifeHub.Web.Services;

namespace MyLifeHub.Web.Pages.Public;

/// <summary>Anonim ziyaretçi görünümü: yalnızca yayımlanmış, onaylı sürüm. Taslak ve özel veriler asla buradan gelmez.</summary>
public class SiteModel : PageModel
{
    private readonly SiteService _site;
    public SiteModel(SiteService site) => _site = site;
    public SiteView View { get; set; } = null!;
    public string Slug { get; set; } = "";
    public bool AiAvailable { get; set; }

    public async Task<IActionResult> OnGetAsync(string slug, [FromServices] IAiClient ai)
    {
        Slug = slug;
        var (view, _) = await _site.GetLive(slug);
        if (view is null) return NotFound();
        View = view; AiAvailable = ai.IsConfigured;
        Response.Headers["Cache-Control"] = "no-store"; // yayından kaldırma hemen etkili olsun
        return Page();
    }
}
