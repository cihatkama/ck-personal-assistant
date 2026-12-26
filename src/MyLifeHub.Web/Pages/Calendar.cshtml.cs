using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MyLifeHub.Web.Data;
using MyLifeHub.Web.Domain;
using MyLifeHub.Web.Services;

namespace MyLifeHub.Web.Pages;

public class EventForm
{
    public int? Id { get; set; }
    public string Title { get; set; } = "";
    public DateTime? Start { get; set; }
    public DateTime? End { get; set; }
    public string Category { get; set; } = EventCategories.Personal;
    public string Place { get; set; } = "";
    public string Notes { get; set; } = "";
    public int? ReminderMinutes { get; set; } = 30;
    public int? PersonId { get; set; }
    public bool ConfirmConflict { get; set; }
}

public class CalendarModel : AppPage
{
    [BindProperty(SupportsGet = true)] public string? Start { get; set; }
    // Boş form alanı (ör. cat=) model bağlamada null gelir; null'a karşı güvenli tutulur.
    private string _cat = "", _view = "week";
    [BindProperty(SupportsGet = true)] public string Cat { get => _cat; set => _cat = value ?? ""; }
    [BindProperty(SupportsGet = true)] public string View { get => _view; set => _view = string.IsNullOrEmpty(value) ? "week" : value; }
    [BindProperty(SupportsGet = true)] public int? Open { get; set; }
    [BindProperty(SupportsGet = true)] public int? Edit { get; set; }
    // Ay/yıl seçici: seçilen ayın ilk perşembesini içeren hafta gösterilir (ISO hafta kuralı).
    [BindProperty(SupportsGet = true)] public int? Month { get; set; }
    [BindProperty(SupportsGet = true)] public int? Year { get; set; }

    /// <summary>Gösterilen haftanın ait olduğu ay/yıl (haftanın perşembesine göre).</summary>
    public int SelMonth => WeekStart.AddDays(3).Month;
    public int SelYear => WeekStart.AddDays(3).Year;
    public IEnumerable<int> YearOptions()
    {
        var y = UC.Today.Year;
        return Enumerable.Range(Math.Min(y - 5, SelYear), Math.Max(y + 5, SelYear) - Math.Min(y - 5, SelYear) + 1);
    }

    [BindProperty] public EventForm Form { get; set; } = new();
    [BindProperty] public string? Command { get; set; }

    public DateOnly WeekStart { get; set; }
    public List<CalendarEvent> Events { get; set; } = new();
    public List<CalendarEvent> AllWeek { get; set; } = new();
    public List<Person> People { get; set; } = new();
    public CalendarEvent? Opened { get; set; }
    public bool ShowForm { get; set; }
    public ConflictInfo? Conflict { get; set; }
    public string? CommandProblem { get; set; }
    public List<(CalendarEvent A, CalendarEvent B, TimeSlot? Alt)> WeekConflicts { get; set; } = new();
    public KnowledgeItem? ArchivedItem { get; set; }

    public async Task OnGetAsync(string? @new, string? title, string? start, string? end, string? category, int? person)
    {
        await Load();
        if (@new == "1")
        {
            ShowForm = true;
            Form = new EventForm
            {
                Title = title ?? "", Category = category ?? EventCategories.Personal, PersonId = person,
                Start = DateTime.TryParse(start, out var s) ? s : UC.LocalNow.Date.AddHours(UC.LocalNow.Hour + 1),
            };
            Form.End = DateTime.TryParse(end, out var e) ? e : Form.Start!.Value.AddHours(1);
            Conflict = await Calendar.CheckConflicts(Form.Start.Value, Form.End.Value);
        }
        else if (Edit is { } editId && await Db.Events.FirstOrDefaultAsync(x => x.Id == editId) is { } ev)
        {
            ShowForm = true;
            Form = new EventForm
            {
                Id = ev.Id, Title = ev.Title, Start = UC.ToLocal(ev.StartUtc), End = UC.ToLocal(ev.EndUtc), Category = ev.Category,
                Place = ev.Place, Notes = ev.Notes, ReminderMinutes = ev.ReminderMinutesBefore, PersonId = ev.PersonId,
            };
        }
        if (Open is { } oid) Opened = await Db.Events.FirstOrDefaultAsync(x => x.Id == oid);
        if (Opened is not null) ArchivedItem = await Db.Knowledge.FirstOrDefaultAsync(k => k.ArchivedFromEventKey == "event:" + Opened.Id);
    }

    private async Task Load()
    {
        var today = UC.Today;
        WeekStart = DateOnly.TryParse(Start, out var s) ? s : today;
        if (Month is >= 1 and <= 12 && Year is >= 2000 and <= 2100)
        {
            var first = new DateOnly(Year.Value, Month.Value, 1);
            WeekStart = first.AddDays(((int)DayOfWeek.Thursday - (int)first.DayOfWeek + 7) % 7);
        }
        WeekStart = WeekStart.AddDays(-(((int)WeekStart.DayOfWeek + 6) % 7));
        var from = WeekStart.ToDateTime(TimeOnly.MinValue);
        AllWeek = await Calendar.Between(from, from.AddDays(7));
        Events = string.IsNullOrEmpty(Cat) ? AllWeek : AllWeek.Where(e => e.Category == Cat).ToList();
        People = await Db.People.Where(p => !p.Archived).OrderBy(p => p.Name).ToListAsync();

        // Planlama asistanı: haftadaki çakışmalar ve alternatif saat
        for (var i = 0; i < AllWeek.Count; i++)
            for (var j = i + 1; j < AllWeek.Count; j++)
                if (Calendar.ToSlot(AllWeek[i]).Overlaps(Calendar.ToSlot(AllWeek[j])))
                {
                    var busy = AllWeek.Where(x => x.Id != AllWeek[j].Id).Select(Calendar.ToSlot);
                    WeekConflicts.Add((AllWeek[i], AllWeek[j], Scheduling.SuggestAlternative(Calendar.ToSlot(AllWeek[j]), busy, CalendarService.DayStart, CalendarService.DayEnd)));
                }
    }

    public async Task<IActionResult> OnPostSaveAsync()
    {
        await Load();
        if (Form.Start is null || Form.End is null) { Flash = "Başlangıç ve bitiş zamanı gerekli."; FlashKind = "err"; ShowForm = true; return Page(); }
        var err = CalendarService.Validate(Form.Title, Form.Start.Value, Form.End.Value);
        if (err is not null) { ShowForm = true; Flash = null; ModelState.AddModelError("", err); ViewData["FormError"] = err; return Page(); }

        var conflict = await Calendar.CheckConflicts(Form.Start.Value, Form.End.Value, Form.Id);
        if (conflict.Conflicts.Count > 0 && !Form.ConfirmConflict)
        {
            ShowForm = true; Conflict = conflict;
            return Page();
        }
        var (e, error) = await Calendar.Save(Form.Id, Form.Title, Form.Start.Value, Form.End.Value, Form.Category, Form.Place, Form.Notes, Form.ReminderMinutes, Form.PersonId);
        if (e is null) { ShowForm = true; ViewData["FormError"] = error; return Page(); }
        return Back($"/Calendar?start={Form.Start.Value:yyyy-MM-dd}", "Etkinlik kaydedildi.");
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        await Calendar.Delete(id);
        return Back("/Calendar", "Etkinlik silindi; bekleyen hatırlatması iptal edildi.");
    }

    public async Task<IActionResult> OnPostArchiveAsync(int id, string? note)
    {
        var (item, created) = await Calendar.ArchiveEvent(id, note);
        return Back($"/Knowledge?item={item.Id}", created ? "Etkinlik Kişisel Bilgi Merkezi’ne kaydedildi." : "Etkinlik zaten arşivde; yeni kopya oluşturulmadı.");
    }

    public async Task<IActionResult> OnPostCommandAsync()
    {
        await Load();
        var (draft, conflict, problem) = await Assistant.ParseCommand(Command ?? "");
        if (problem is not null) { CommandProblem = problem; return Page(); }
        ShowForm = true; Conflict = conflict;
        Form = new EventForm { Title = draft.Title, Start = draft.StartLocal, End = draft.EndLocal, Category = draft.Category };
        return Page();
    }

    public async Task<IActionResult> OnPostIcsAsync(IFormFile? file)
    {
        if (file is null) return Back("/Calendar", "Dosya seçin.", "err");
        using var ms = new MemoryStream(); await file.CopyToAsync(ms);
        var check = UploadValidator.Check(file.FileName, ms.ToArray(), "ics");
        if (!check.Ok) return Back("/Calendar", check.Error, "err");
        var events = CalendarService.ParseIcs(System.Text.Encoding.UTF8.GetString(ms.ToArray()));
        var (added, updated) = await Calendar.SyncExternal("ics:" + file.FileName, events);
        return Back("/Calendar", $"Harici takvim eşitlendi: {added} yeni, {updated} güncellenen etkinlik.");
    }

    public static string CssCat(string cat) => cat == EventCategories.Work ? "İş" : cat == EventCategories.Family ? "Aile" : "Kisisel";
}
