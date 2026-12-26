using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MyLifeHub.Web.Data;
using MyLifeHub.Web.Services;

namespace MyLifeHub.Web.Pages;

/// <summary>Tüm özel sayfaların tabanı: servis erişimi ve tek seferlik ileti.</summary>
public abstract class AppPage : PageModel
{
    private T S<T>() where T : notnull => HttpContext.RequestServices.GetRequiredService<T>();

    public AppDb Db => S<AppDb>();
    public UserContext UC => S<UserContext>();
    public ReminderService Reminders => S<ReminderService>();
    public KnowledgeService Knowledge => S<KnowledgeService>();
    public SiteService Site => S<SiteService>();
    public FinanceService Finance => S<FinanceService>();
    public CalendarService Calendar => S<CalendarService>();
    public AssistantService Assistant => S<AssistantService>();
    public IAiClient Ai => S<IAiClient>();

    public string? Flash { get => TempData["flash"] as string; set => TempData["flash"] = value; }
    public string? FlashKind { get => TempData["flashKind"] as string; set => TempData["flashKind"] = value; }

    protected IActionResult Back(string url, string? msg = null, string kind = "ok")
    {
        if (msg is not null) { Flash = msg; FlashKind = kind; }
        return Redirect(url);
    }

    public static string Initials(string name) =>
        string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => char.ToUpper(p[0], Fmt.Tr)));
}
