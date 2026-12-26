using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MyLifeHub.Web.Data;
using MyLifeHub.Web.Domain;
using MyLifeHub.Web.Services;

namespace MyLifeHub.Web.Pages;

public class IndexModel : AppPage
{
    [BindProperty(SupportsGet = true)] public string? Day { get; set; }

    public string FirstName { get; set; } = "";
    public DateOnly Today { get; set; }
    public DateOnly Selected { get; set; }
    public DateOnly WeekStart { get; set; }
    public int WeekEventCount { get; set; }
    public int RenewalsThisMonth { get; set; }
    public List<CalendarEvent> DayEvents { get; set; } = new();
    public List<SiteSuggestion> Suggestions { get; set; } = new();
    public List<Subscription> Renewals { get; set; } = new();
    public List<Subscription> SubSuggestions { get; set; } = new();
    public List<UpcomingDate> NearDates { get; set; } = new();

    public async Task OnGetAsync()
    {
        Today = UC.Today;
        FirstName = (await Db.Users.Where(u => u.Id == Db.CurrentUserId).Select(u => u.DisplayName).FirstAsync()).Split(' ')[0];
        Selected = DateOnly.TryParse(Day, out var d) ? d : Today;
        WeekStart = Today.AddDays(-(((int)Today.DayOfWeek + 6) % 7));
        var from = WeekStart.ToDateTime(TimeOnly.MinValue);
        WeekEventCount = (await Calendar.Between(from, from.AddDays(7))).Count;
        DayEvents = await Calendar.Between(Selected.ToDateTime(TimeOnly.MinValue), Selected.AddDays(1).ToDateTime(TimeOnly.MinValue));

        await Site.RefreshSuggestions();
        Suggestions = await Db.SiteSuggestions.Where(s => s.Status == SuggestionStatus.Pending).ToListAsync();

        var subs = await Db.Subscriptions.ToListAsync();
        var active = subs.Where(s => s.Status == SubscriptionStatus.Active && s.RenewalDate is not null).ToList();
        Renewals = active.Where(s => s.RenewalDate >= Today && s.RenewalDate <= Today.AddDays(14)).OrderBy(s => s.RenewalDate).ToList();
        RenewalsThisMonth = active.Count(s => s.RenewalDate!.Value.Year == Today.Year && s.RenewalDate.Value.Month == Today.Month && s.RenewalDate >= Today);
        SubSuggestions = subs.Where(s => s.Status == SubscriptionStatus.Suggested).ToList();
        NearDates = (await Assistant.UpcomingDates(7)).Take(3).ToList();
    }
}
