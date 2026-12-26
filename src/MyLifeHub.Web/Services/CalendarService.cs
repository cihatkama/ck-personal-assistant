using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MyLifeHub.Web.Data;
using MyLifeHub.Web.Domain;

namespace MyLifeHub.Web.Services;

public sealed record EventDraft(
    string Title, DateTime? StartLocal, DateTime? EndLocal, string Category, string Place, string Notes,
    int? PersonId = null, int? ReminderMinutes = 30);

public sealed record ConflictInfo(List<CalendarEvent> Conflicts, TimeSlot? Alternative);

public sealed class CalendarService
{
    public static readonly TimeOnly DayStart = new(8, 0);
    public static readonly TimeOnly DayEnd = new(21, 0);

    private readonly AppDb _db;
    private readonly UserContext _uc;
    private readonly ReminderService _reminders;

    public CalendarService(AppDb db, UserContext uc, ReminderService reminders) { _db = db; _uc = uc; _reminders = reminders; }

    public static string? Validate(string title, DateTime start, DateTime end) =>
        string.IsNullOrWhiteSpace(title) ? "Başlık gerekli." :
        end <= start ? "Bitiş zamanı başlangıçtan sonra olmalı." : null;

    public async Task<List<CalendarEvent>> Between(DateTime startLocal, DateTime endLocal)
    {
        var s = _uc.ToUtc(startLocal); var e = _uc.ToUtc(endLocal);
        return await _db.Events.Where(x => x.StartUtc < e && x.EndUtc > s).OrderBy(x => x.StartUtc).ToListAsync();
    }

    public TimeSlot ToSlot(CalendarEvent e) => new(_uc.ToLocal(e.StartUtc), _uc.ToLocal(e.EndUtc));

    /// <summary>FR-TAK-04: çakışmaları ve etkinliğin süresine uygun alternatifi döner.</summary>
    public async Task<ConflictInfo> CheckConflicts(DateTime startLocal, DateTime endLocal, int? ignoreEventId = null)
    {
        var day = startLocal.Date;
        var sameDay = await Between(day.AddDays(-1), day.AddDays(8));
        var busy = sameDay.Where(e => e.Id != ignoreEventId).ToList();
        var cand = new TimeSlot(startLocal, endLocal);
        var hits = busy.Where(b => cand.Overlaps(ToSlot(b))).ToList();
        TimeSlot? alt = null;
        if (hits.Count > 0)
            alt = Scheduling.SuggestAlternative(cand, busy.Select(ToSlot), DayStart, DayEnd);
        return new ConflictInfo(hits, alt);
    }

    public async Task<(CalendarEvent? Event, string? Error)> Save(int? id, string title, DateTime startLocal, DateTime endLocal,
        string category, string place, string notes, int? reminderMinutes, int? personId)
    {
        var err = Validate(title, startLocal, endLocal);
        if (err is not null) return (null, err);
        if (!EventCategories.All.Contains(category)) category = EventCategories.Personal;

        CalendarEvent? e = id is null ? null : await _db.Events.FirstOrDefaultAsync(x => x.Id == id);
        if (id is not null && e is null) return (null, "Etkinlik bulunamadı.");
        e ??= _db.Events.Add(new CalendarEvent()).Entity;
        e.Title = title.Trim(); e.StartUtc = _uc.ToUtc(startLocal); e.EndUtc = _uc.ToUtc(endLocal);
        e.Category = category; e.Place = place ?? ""; e.Notes = notes ?? "";
        e.ReminderMinutesBefore = reminderMinutes; e.PersonId = personId;
        await _db.SaveChangesAsync();
        await _reminders.SyncEvent(e);
        return (e, null);
    }

    public async Task Delete(int id)
    {
        var e = await _db.Events.FirstOrDefaultAsync(x => x.Id == id);
        if (e is null) return;
        _db.Events.Remove(e);
        await _db.SaveChangesAsync();
        await _reminders.CancelEvent(id); // silinen etkinliğin bekleyen hatırlatması iptal edilir
    }

    /// <summary>FR-TAK-06: tamamlanmış etkinliği not ve belgeleriyle arşive kaydeder; ikinci kez bağlanınca kopya oluşmaz.</summary>
    public async Task<(KnowledgeItem Item, bool Created)> ArchiveEvent(int eventId, string? note)
    {
        var e = await _db.Events.FirstAsync(x => x.Id == eventId);
        var key = $"event:{e.Id}";
        var existing = await _db.Knowledge.FirstOrDefaultAsync(k => k.ArchivedFromEventKey == key);
        e.Completed = true;
        if (existing is not null)
        {
            if (!string.IsNullOrWhiteSpace(note) && !existing.Body.Contains(note)) existing.Body = (existing.Body + "\n" + note).Trim();
            await _db.SaveChangesAsync();
            await _reminders.SyncEvent(e);
            return (existing, false);
        }
        var s = DateOnly.FromDateTime(_uc.ToLocal(e.StartUtc));
        var item = new KnowledgeItem
        {
            Kind = KnowledgeKind.Activity, Title = e.Title, StartDate = s, EndDate = DateOnly.FromDateTime(_uc.ToLocal(e.EndUtc)),
            Place = e.Place, Summary = e.Notes, Body = note ?? "", Collection = e.Category == EventCategories.Work ? "Kariyer" : e.Category,
            EventId = e.Id, PersonId = e.PersonId, ArchivedFromEventKey = key,
        };
        _db.Knowledge.Add(item);
        await _db.SaveChangesAsync();
        item.SearchText = KnowledgeService.BuildSearchText(item, Array.Empty<KnowledgeFile>());
        await _db.SaveChangesAsync();
        await _reminders.SyncEvent(e);
        return (item, true);
    }

    // ---------- Harici takvim eşitleme (FR-TAK-07) ----------

    public sealed record IcsEvent(string Uid, string Title, DateTime StartUtc, DateTime EndUtc, string Place, string Notes);

    public static List<IcsEvent> ParseIcs(string ics)
    {
        // Katlanmış satırları aç
        var text = Regex.Replace(ics.Replace("\r\n", "\n"), @"\n[ \t]", "");
        var result = new List<IcsEvent>();
        foreach (Match m in Regex.Matches(text, @"BEGIN:VEVENT(.*?)END:VEVENT", RegexOptions.Singleline))
        {
            string? Prop(string name)
            {
                var pm = Regex.Match(m.Groups[1].Value, $@"^{name}(?:;[^:\n]*)?:(.*)$", RegexOptions.Multiline);
                return pm.Success ? pm.Groups[1].Value.Trim() : null;
            }
            DateTime? Dt(string name)
            {
                var v = Prop(name);
                if (v is null) return null;
                var fm = Regex.Match(v, @"^(\d{4})(\d{2})(\d{2})(?:T(\d{2})(\d{2})(\d{2})(Z)?)?$");
                if (!fm.Success) return null;
                var dt = new DateTime(int.Parse(fm.Groups[1].Value), int.Parse(fm.Groups[2].Value), int.Parse(fm.Groups[3].Value),
                    fm.Groups[4].Success ? int.Parse(fm.Groups[4].Value) : 0, fm.Groups[5].Success ? int.Parse(fm.Groups[5].Value) : 0,
                    fm.Groups[6].Success ? int.Parse(fm.Groups[6].Value) : 0, DateTimeKind.Utc);
                return dt;
            }
            var uid = Prop("UID");
            var start = Dt("DTSTART");
            if (uid is null || start is null) continue;
            var end = Dt("DTEND") ?? start.Value.AddHours(1);
            string Unesc(string? s) => (s ?? "").Replace("\\n", "\n").Replace("\\,", ",").Replace("\\;", ";");
            result.Add(new IcsEvent(uid, Unesc(Prop("SUMMARY")), start.Value, end, Unesc(Prop("LOCATION")), Unesc(Prop("DESCRIPTION"))));
        }
        return result;
    }

    /// <summary>Aynı dış kimlik tekrar geldiğinde kayıt güncellenir, kopya oluşmaz.</summary>
    public async Task<(int Added, int Updated)> SyncExternal(string source, IEnumerable<IcsEvent> events)
    {
        int added = 0, updated = 0;
        foreach (var x in events)
        {
            var e = await _db.Events.FirstOrDefaultAsync(v => v.ExternalSource == source && v.ExternalId == x.Uid);
            var isNew = e is null;
            e ??= _db.Events.Add(new CalendarEvent { ExternalSource = source, ExternalId = x.Uid, Category = EventCategories.Work }).Entity;
            e.Title = x.Title; e.StartUtc = x.StartUtc; e.EndUtc = x.EndUtc <= x.StartUtc ? x.StartUtc.AddHours(1) : x.EndUtc;
            e.Place = x.Place; e.Notes = x.Notes;
            await _db.SaveChangesAsync();
            if (isNew) added++; else updated++;
        }
        return (added, updated);
    }

    /// <summary>Kategori tahmini: komut metninden.</summary>
    public static string GuessCategory(string text)
    {
        var f = TurkishDateParser.Fold(text);
        if (Regex.IsMatch(f, @"aile|okul|dogum gunu|yildonumu|anne|baba|es |cocuk|deniz|ege")) return EventCategories.Family;
        if (Regex.IsMatch(f, @"toplanti|sunum|butce|proje|musteri|is |ofis|calistay|egitim")) return EventCategories.Work;
        return EventCategories.Personal;
    }
}
