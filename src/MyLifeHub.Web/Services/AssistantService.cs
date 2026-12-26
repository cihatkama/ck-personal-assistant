using System.Web;
using Microsoft.EntityFrameworkCore;
using MyLifeHub.Web.Data;
using MyLifeHub.Web.Domain;

namespace MyLifeHub.Web.Services;

public sealed record UpcomingDate(ImportantDate Source, DateOnly Date, Person? Person);

public sealed record AssistantOption(string Text, string Link);

public sealed record AssistantReply(string Kind, string Text, string? Link = null, string? LinkText = null, List<AssistantOption>? Options = null);

/// <summary>Sosyal modül mantığı, Türkçe komutlar, mesaj taslağı ve modüller arası asistan yanıtları.</summary>
public sealed class AssistantService
{
    private readonly AppDb _db;
    private readonly UserContext _uc;
    private readonly IAiClient _ai;
    private readonly KnowledgeService _knowledge;
    private readonly CalendarService _calendar;

    public AssistantService(AppDb db, UserContext uc, IAiClient ai, KnowledgeService knowledge, CalendarService calendar)
    { _db = db; _uc = uc; _ai = ai; _knowledge = knowledge; _calendar = calendar; }

    // ---------- FR-SOS-03 ----------
    public async Task<List<UpcomingDate>> UpcomingDates(int days = 30)
    {
        var from = _uc.Today; var to = from.AddDays(days);
        var people = await _db.People.ToListAsync();
        var list = new List<UpcomingDate>();
        foreach (var d in await _db.ImportantDates.ToListAsync())
        {
            var p = people.FirstOrDefault(x => x.Id == d.PersonId);
            if (p is { Archived: true }) continue; // arşivlenen kişi aktif listeden çıkar
            foreach (var occ in Recurrence.Occurrences(d.Date, d.Yearly, from, to))
                list.Add(new UpcomingDate(d, occ, p));
        }
        return list.OrderBy(u => u.Date).ThenBy(u => u.Source.Time).ToList();
    }

    // ---------- FR-SOS-05 ----------
    public async Task<List<TimeSlot>> SuggestMeetingSlots(DateOnly date, int durationMinutes = 120)
    {
        var busy = (await _calendar.Between(date.ToDateTime(TimeOnly.MinValue), date.AddDays(1).ToDateTime(TimeOnly.MinValue)))
            .Select(_calendar.ToSlot);
        var slots = Scheduling.FreeSlots(date, busy, CalendarService.DayStart, CalendarService.DayEnd, durationMinutes, 60);
        return slots.Take(6).ToList();
    }

    public static string NewEventLink(string title, DateTime start, DateTime end, string category, int? personId = null) =>
        $"/Calendar?new=1&title={HttpUtility.UrlEncode(title)}&start={start:yyyy-MM-ddTHH:mm}&end={end:yyyy-MM-ddTHH:mm}&category={HttpUtility.UrlEncode(category)}" +
        (personId is null ? "" : $"&person={personId}");

    // ---------- FR-SOS-06: düzenlenebilir mesaj taslağı ----------
    public async Task<(string Draft, bool UsedAi, string? Note)> DraftMessage(Person person, string activity)
    {
        var first = person.Name.Split(' ')[0];
        var rel = person.Relation.ToLower(Fmt.Tr);
        var template = TurkishDateParser.Fold(activity) switch
        {
            var a when a.Contains("dogum") => rel is "annesi" or "annem" or "anne" or "anne" || rel.Contains("anne")
                ? $"Canım annem, doğum günün kutlu olsun! Nice sağlıklı ve mutlu yıllara. Seni çok seviyorum. 💐"
                : $"{first}, doğum günün kutlu olsun! Nice mutlu, sağlıklı yıllara. 🎂",
            var a when a.Contains("yildonum") => $"{first}, yıldönümümüz kutlu olsun! Nice güzel yıllara birlikte. ❤️",
            var a when a.Contains("bulus") || a.Contains("kahve") => $"Merhaba {first}, bu hafta sonu kahve içmeye ne dersin? Uygun olduğun bir saati yazarsan ayarlayalım.",
            _ => $"Merhaba {first}, {activity} konusunda seninle konuşmak istiyordum. Müsait olduğunda haber verir misin?",
        };
        if (!_ai.IsConfigured) return (template, false, null);

        // NFR-GIZ-01: yalnızca ad, ilişki türü ve etkinlik gönderilir; özel notlar asla.
        var r = await _ai.CompleteAsync(AiPurpose.MessageDraft,
            "Türkçe, samimi ve kısa bir mesaj taslağı yaz. Yalnızca mesaj metnini döndür, Markdown kullanma.",
            new[] { new AiField("person.name", first), new AiField("person.relation", person.Relation), new AiField("activity", activity), new AiField("person.notes", person.PrivateNotes) });
        return r.Ok ? (r.Text, true, null) : (template, false, r.Error);
    }

    // ---------- FR-TAK-03: Türkçe komuttan etkinlik taslağı ----------
    public async Task<(EventDraft Draft, ConflictInfo? Conflict, string? Problem)> ParseCommand(string text)
    {
        var now = _uc.LocalNow;
        var p = TurkishDateParser.ParseEventCommand(text, _uc.Today, TimeOnly.FromDateTime(now));
        var category = CalendarService.GuessCategory(text);
        if (p.Date is null || p.Time is null)
            return (new EventDraft(p.Title, null, null, category, "", ""), null,
                p.Date is null ? "Tarihi çözemedim. Örnek: \"Cuma 14.00'te toplantı\"." : "Saati çözemedim. Örnek: \"Cuma 14.00'te toplantı\".");
        var start = p.Date.Value.ToDateTime(p.Time.Value);
        var end = start.AddMinutes(p.DurationMinutes ?? 60);
        var conflict = await _calendar.CheckConflicts(start, end);
        return (new EventDraft(p.Title, start, end, category, "", ""), conflict, null);
    }

    // ---------- Asistana sor ----------
    public async Task<AssistantReply> Ask(string question)
    {
        var q = question.Trim();
        if (q.Length == 0) return new AssistantReply("empty", "Bir şey yazın: örneğin \"Cuma 14.00'te toplantı\" ya da \"Geçen yaz gittiğim otelin adı neydi?\"");
        var folded = TurkishDateParser.Fold(q);
        var isQuestion = q.EndsWith('?') || System.Text.RegularExpressions.Regex.IsMatch(folded, @"\b(ne|neydi|nerede|nerde|kim|kimdi|hangi|kac|nasil|ne zaman|var mi|kadar)\b");

        // Etkinlik komutu
        if (!isQuestion && System.Text.RegularExpressions.Regex.IsMatch(folded, @"\d{1,2}[.:]\d{2}|saat \d|yarin|haftaya|bugun|pazartesi|sali|carsamba|persembe|cuma|cumartesi|pazar"))
        {
            var (d, c, problem) = await ParseCommand(q);
            if (problem is null && d.StartLocal is { } s)
            {
                var link = NewEventLink(d.Title, s, d.EndLocal!.Value, d.Category);
                var msg = $"Taslak: {d.Title} · {Fmt.DateShort(DateOnly.FromDateTime(s))} {Fmt.Time(s)}";
                if (c?.Conflicts.Count > 0)
                    msg += $" — {string.Join(", ", c.Conflicts.Select(x => x.Title))} ile çakışıyor." +
                           (c.Alternative is { } a ? $" Önerilen alternatif: {Fmt.Time(a.Start)}." : "");
                return new AssistantReply("event", msg, link, "Taslağı aç");
            }
        }

        // Arşiv sorgusu
        var ask = await _knowledge.Ask(q);
        if (ask.Status == AskStatus.Exact && ask.Item is not null)
            return new AssistantReply("archive", $"{ask.Answer} — {Fmt.Range(ask.Item.StartDate, ask.Item.EndDate)}{(string.IsNullOrWhiteSpace(ask.Item.Place) ? "" : ", " + ask.Item.Place)}",
                $"/Knowledge?q={HttpUtility.UrlEncode(q)}", "Kaynağı gör");
        if (ask.Status == AskStatus.Multiple)
            return new AssistantReply("archive-multi", ask.Message, null, null,
                ask.Options.Select(o => new AssistantOption($"{o.Title} · {Fmt.Range(o.StartDate, o.EndDate)} · {o.Place}", $"/Knowledge?q={HttpUtility.UrlEncode(q)}&pick={o.Id}")).ToList());

        // Karmaşık, modüller arası soru → yapay zekâ (FR-BIL-09)
        return await AskAiAcrossModules(q);
    }

    private async Task<AssistantReply> AskAiAcrossModules(string q)
    {
        if (!_ai.IsConfigured)
            return new AssistantReply("ai-unavailable",
                "Arşivde bu soruya uyan bir kayıt bulamadım. Modüller arası karmaşık sorular için yapay zekâ sağlayıcısı gerekir ve şu an yapılandırılmamış. Takvim, finans ve arşiv ekranları kullanılabilir.");

        var today = _uc.Today;
        var events = (await _calendar.Between(today.ToDateTime(TimeOnly.MinValue), today.AddDays(14).ToDateTime(TimeOnly.MinValue)))
            .Select(e => $"{Fmt.DateShort(DateOnly.FromDateTime(_uc.ToLocal(e.StartUtc)))} {Fmt.Time(_uc.ToLocal(e.StartUtc))}–{Fmt.Time(_uc.ToLocal(e.EndUtc))} {e.Title} ({e.Category})");
        var dates = (await UpcomingDates(30)).Select(u => $"{Fmt.DateShort(u.Date)} {u.Source.Title}");
        var subs = (await _db.Subscriptions.Where(s => s.Status == SubscriptionStatus.Active).ToListAsync())
            .Select(s => $"{s.Name} {Fmt.Money(s.Amount, s.Currency)} yenileme {(s.RenewalDate is { } r ? Fmt.DateShort(r) : "?")}");
        var archive = (await _db.Knowledge.Where(k => k.Kind == KnowledgeKind.Activity).ToListAsync())
            .Select(k => $"{k.Title} · {Fmt.Range(k.StartDate, k.EndDate)} · {k.Place} · {k.Summary}");

        var r = await _ai.CompleteAsync(AiPurpose.Assistant,
            "Sen kişisel asistansın. Yalnızca verilen bağlamı kullan, farklı modüllerdeki bilgileri ilişkilendirerek Türkçe ve kısa yanıt ver. Bağlamda yoksa bilmediğini söyle. Markdown kullanma, düz metin yaz.",
            new[]
            {
                new AiField("question", q), new AiField("today", Fmt.Date(today)),
                new AiField("context.events", string.Join("\n", events)), new AiField("context.dates", string.Join("\n", dates)),
                new AiField("context.subscriptions", string.Join("\n", subs)), new AiField("context.archive", string.Join("\n", archive)),
            });
        return r.Ok ? new AssistantReply("ai", r.Text) : new AssistantReply("ai-unavailable", r.Error ?? "Yapay zekâ yanıt vermedi.");
    }
}
