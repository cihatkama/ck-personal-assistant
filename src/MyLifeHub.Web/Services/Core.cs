using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MyLifeHub.Web.Data;
using MyLifeHub.Web.Domain;

namespace MyLifeHub.Web.Services;

public sealed class HttpCurrentUser : ICurrentUser
{
    private readonly IHttpContextAccessor _http;
    public HttpCurrentUser(IHttpContextAccessor http) => _http = http;

    public int? UserId =>
        int.TryParse(_http.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}

/// <summary>Kullanıcı saat dilimi ve biçimleme yardımcıları (NFR-YER-01).</summary>
public sealed class UserContext
{
    private readonly AppDb _db;
    private readonly IClock _clock;
    private TimeZoneInfo? _tz;

    public UserContext(AppDb db, IClock clock) { _db = db; _clock = clock; }

    public IClock Clock => _clock;

    public TimeZoneInfo TimeZone
    {
        get
        {
            if (_tz is not null) return _tz;
            var id = _db.Users.Where(u => u.Id == _db.CurrentUserId).Select(u => u.TimeZoneId).FirstOrDefault();
            return _tz = SystemClock.ResolveTimeZone(id ?? "Europe/Istanbul");
        }
    }

    /// <summary>Kullanıcı saat dilimindeki şimdiki yerel zaman.</summary>
    public DateTime LocalNow => _clock is SystemClock sc && sc.IsFixed
        ? _clock.LocalNow
        : TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZone);

    public DateOnly Today => DateOnly.FromDateTime(LocalNow);
    public DateTime ToLocal(DateTime utc) => _clock.ToLocal(utc, TimeZone);
    public DateTime ToUtc(DateTime local) => _clock.ToUtc(local, TimeZone);
}

public static class Fmt
{
    public static readonly System.Globalization.CultureInfo Tr = new("tr-TR");

    /// <summary>12.345,67 ₺</summary>
    public static string Money(decimal amount, string currency = "TRY")
    {
        var symbol = currency switch { "TRY" => "₺", "USD" => "$", "EUR" => "€", "GBP" => "£", _ => currency };
        var s = Math.Abs(amount).ToString("#,##0.00", Tr);
        var sign = amount < 0 ? "-" : "";
        return currency == "TRY" ? $"{sign}{s} ₺" : $"{sign}{s} {symbol}";
    }

    public static string MoneyShort(decimal amount, string currency = "TRY") =>
        Math.Abs(amount % 1) < 0.005m
            ? (currency == "TRY" ? $"{(amount < 0 ? "-" : "")}{Math.Abs(amount).ToString("#,##0", Tr)} ₺" : Money(amount, currency))
            : Money(amount, currency);

    public static string Date(DateOnly d) => d.ToString("d MMMM yyyy", Tr);
    public static string DateShort(DateOnly d) => d.ToString("dd.MM.yyyy", Tr);
    public static string Day(DateOnly d) => d.ToString("dddd", Tr);
    public static string Range(DateOnly? s, DateOnly? e)
    {
        if (s is null) return "";
        if (e is null || e == s) return Date(s.Value);
        return s.Value.Month == e.Value.Month && s.Value.Year == e.Value.Year
            ? $"{s.Value.Day}–{e.Value.Day} {e.Value.ToString("MMMM yyyy", Tr)}"
            : $"{Date(s.Value)} – {Date(e.Value)}";
    }
    public static string Time(DateTime t) => t.ToString("HH.mm", Tr);
}

/// <summary>FR-TAK-05, FR-FIN-06, FR-SOS-03: Hatırlatmaları güncel kayıt durumuna göre üretir.</summary>
public sealed class ReminderService
{
    private readonly AppDb _db;
    private readonly UserContext _uc;

    public ReminderService(AppDb db, UserContext uc) { _db = db; _uc = uc; }

    private async Task CancelPending(ReminderKind kind, int refId)
    {
        var pending = await _db.Reminders.Where(r => r.Kind == kind && r.RefId == refId && !r.Cancelled).ToListAsync();
        foreach (var r in pending) r.Cancelled = true;
    }

    public async Task SyncEvent(CalendarEvent e)
    {
        await CancelPending(ReminderKind.Event, e.Id);
        if (e.ReminderMinutesBefore is { } min && !e.Completed)
        {
            _db.Reminders.Add(new Reminder
            {
                Kind = ReminderKind.Event, RefId = e.Id,
                FireAtUtc = Scheduling.ReminderTime(e.StartUtc, min),
                Message = $"{e.Title} {(min >= 60 && min % 60 == 0 ? $"{min / 60} saat" : $"{min} dakika")} sonra başlıyor.",
                LinkUrl = $"/Calendar?open={e.Id}",
            });
        }
        await _db.SaveChangesAsync();
    }

    public async Task CancelEvent(int eventId)
    {
        await CancelPending(ReminderKind.Event, eventId);
        await _db.SaveChangesAsync();
    }

    public async Task SyncSubscription(Subscription s)
    {
        await CancelPending(ReminderKind.Subscription, s.Id);
        if (s.Status == SubscriptionStatus.Active && s.RenewalDate is { } renew)
        {
            var fire = _uc.ToUtc(renew.AddDays(-s.RemindDaysBefore).ToDateTime(new TimeOnly(9, 0)));
            _db.Reminders.Add(new Reminder
            {
                Kind = ReminderKind.Subscription, RefId = s.Id, FireAtUtc = fire,
                Message = $"{s.Name} {Fmt.Date(renew)} tarihinde yenilenecek ({Fmt.Money(s.Amount, s.Currency)}).",
                LinkUrl = $"/Finance?sub={s.Id}#uyelikler",
            });
        }
        if (s.Status == SubscriptionStatus.Active && s.AmountAnomaly)
        {
            _db.Reminders.Add(new Reminder
            {
                Kind = ReminderKind.Subscription, RefId = s.Id, FireAtUtc = _uc.ToUtc(_uc.LocalNow),
                Message = $"{s.Name} ödeme tutarında anormal değişiklik görüldü.",
                LinkUrl = $"/Finance?sub={s.Id}#uyelikler",
            });
        }
        await _db.SaveChangesAsync();
    }

    public async Task SyncImportantDate(ImportantDate d)
    {
        await CancelPending(ReminderKind.ImportantDate, d.Id);
        var today = _uc.Today;
        var next = Recurrence.Occurrences(d.Date, d.Yearly, today, today.AddYears(1)).FirstOrDefault();
        if (next != default)
        {
            var fire = _uc.ToUtc(next.AddDays(-d.RemindDaysBefore).ToDateTime(new TimeOnly(9, 0)));
            _db.Reminders.Add(new Reminder
            {
                Kind = ReminderKind.ImportantDate, RefId = d.Id, FireAtUtc = fire,
                Message = d.RemindDaysBefore == 0 ? $"Bugün: {d.Title}" : $"{d.Title} {d.RemindDaysBefore} gün sonra ({Fmt.Date(next)}).",
                LinkUrl = $"/Social?date={d.Id}",
            });
        }
        await _db.SaveChangesAsync();
    }

    public async Task CancelImportantDate(int id)
    {
        await CancelPending(ReminderKind.ImportantDate, id);
        await _db.SaveChangesAsync();
    }

    public async Task CancelSubscription(int id)
    {
        await CancelPending(ReminderKind.Subscription, id);
        await _db.SaveChangesAsync();
    }

    /// <summary>Zamanı gelmiş, iptal edilmemiş bildirimler.</summary>
    public async Task<List<Reminder>> Due()
    {
        var now = _uc.ToUtc(_uc.LocalNow);
        return (await _db.Reminders.Where(r => !r.Cancelled).ToListAsync())
            .Where(r => r.FireAtUtc <= now).OrderByDescending(r => r.FireAtUtc).ToList();
    }
}
