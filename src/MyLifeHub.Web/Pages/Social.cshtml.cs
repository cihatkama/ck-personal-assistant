using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MyLifeHub.Web.Data;
using MyLifeHub.Web.Domain;
using MyLifeHub.Web.Services;

namespace MyLifeHub.Web.Pages;

public class SocialModel : AppPage
{
    [BindProperty(SupportsGet = true)] public int? PersonId { get; set; }
    [BindProperty(SupportsGet = true)] public int? Plan { get; set; }      // önemli gün id'si için boş saat önerisi
    [BindProperty(SupportsGet = true)] public bool ShowArchived { get; set; }

    public List<Person> People { get; set; } = new();
    public List<Person> ArchivedPeople { get; set; } = new();
    public List<UpcomingDate> Upcoming { get; set; } = new();
    public Person? Selected { get; set; }
    public List<ImportantDate> SelectedDates { get; set; } = new();
    public List<(MeetingNote Note, CalendarEvent? Event)> History { get; set; } = new();
    public UpcomingDate? Planning { get; set; }
    public List<TimeSlot> FreeSlots { get; set; } = new();
    public string? DraftText { get; set; }
    public string? DraftNote { get; set; }
    public bool DraftFromAi { get; set; }

    public async Task OnGetAsync()
    {
        await Load();
        if (Plan is { } pid)
        {
            Planning = Upcoming.FirstOrDefault(u => u.Source.Id == pid) ??
                       (await Assistant.UpcomingDates(366)).FirstOrDefault(u => u.Source.Id == pid);
            if (Planning is not null) FreeSlots = await Assistant.SuggestMeetingSlots(Planning.Date);
        }
    }

    private async Task Load()
    {
        var all = await Db.People.OrderBy(p => p.Name).ToListAsync();
        People = all.Where(p => !p.Archived).ToList();
        ArchivedPeople = all.Where(p => p.Archived).ToList();
        Upcoming = await Assistant.UpcomingDates(30);
        if (PersonId is { } id)
        {
            Selected = all.FirstOrDefault(p => p.Id == id);
            if (Selected is not null)
            {
                SelectedDates = await Db.ImportantDates.Where(d => d.PersonId == id).ToListAsync();
                var notes = await Db.MeetingNotes.Where(n => n.PersonId == id).OrderByDescending(n => n.Date).ToListAsync();
                var evIds = notes.Where(n => n.EventId != null).Select(n => n.EventId!.Value).ToList();
                var evs = await Db.Events.Where(e => evIds.Contains(e.Id)).ToListAsync();
                History = notes.Select(n => (n, evs.FirstOrDefault(e => e.Id == n.EventId))).ToList();
            }
        }
    }

    // FR-SOS-01
    public async Task<IActionResult> OnPostPersonAsync(int? id, string name, string relation, string? notes)
    {
        if (string.IsNullOrWhiteSpace(name)) return Back("/Social", "Ad gerekli.", "err");
        var p = id is null ? Db.People.Add(new Person()).Entity : await Db.People.FirstOrDefaultAsync(x => x.Id == id);
        if (p is null) return Back("/Social", "Kişi bulunamadı.", "err");
        p.Name = name.Trim(); p.Relation = (relation ?? "").Trim(); p.PrivateNotes = notes ?? "";
        await Db.SaveChangesAsync();
        return Back($"/Social?personId={p.Id}", "Kişi kaydedildi.");
    }

    public async Task<IActionResult> OnPostArchiveAsync(int id, bool archive)
    {
        var p = await Db.People.FirstOrDefaultAsync(x => x.Id == id);
        if (p is not null) { p.Archived = archive; await Db.SaveChangesAsync(); }
        return Back(archive ? "/Social" : $"/Social?personId={id}", archive ? "Kişi arşivlendi; geçmiş etkinlik bağlantıları korunur." : "Kişi yeniden etkinleştirildi.");
    }

    // FR-SOS-02
    public async Task<IActionResult> OnPostDateAsync(int? id, int? personId, string title, DateOnly date, TimeOnly? time, string? place, bool yearly, int remind)
    {
        if (string.IsNullOrWhiteSpace(title)) return Back("/Social", "Başlık gerekli.", "err");
        var d = id is null ? Db.ImportantDates.Add(new ImportantDate()).Entity : await Db.ImportantDates.FirstOrDefaultAsync(x => x.Id == id);
        if (d is null) return Back("/Social", "Kayıt bulunamadı.", "err");
        d.PersonId = personId; d.Title = title.Trim(); d.Date = date; d.Time = time; d.Place = place ?? ""; d.Yearly = yearly; d.RemindDaysBefore = Math.Clamp(remind, 0, 60);
        await Db.SaveChangesAsync();
        await Reminders.SyncImportantDate(d);
        return Back(personId is null ? "/Social" : $"/Social?personId={personId}", "Önemli gün kaydedildi.");
    }

    public async Task<IActionResult> OnPostDeleteDateAsync(int id)
    {
        var d = await Db.ImportantDates.FirstOrDefaultAsync(x => x.Id == id);
        if (d is not null) { Db.ImportantDates.Remove(d); await Db.SaveChangesAsync(); await Reminders.CancelImportantDate(id); }
        return Back("/Social", "Önemli gün silindi.");
    }

    // FR-SOS-04
    public async Task<IActionResult> OnPostNoteAsync(int personId, string note, DateOnly date, int? eventId)
    {
        if (string.IsNullOrWhiteSpace(note)) return Back($"/Social?personId={personId}", "Not boş olamaz.", "err");
        if (eventId is { } eid && !await Db.Events.AnyAsync(e => e.Id == eid)) eventId = null; // yalnızca kendi etkinliğine bağlanabilir
        Db.MeetingNotes.Add(new MeetingNote { PersonId = personId, Note = note.Trim(), Date = date, EventId = eventId });
        await Db.SaveChangesAsync();
        return Back($"/Social?personId={personId}", "Görüşme notu kaydedildi.");
    }

    // FR-SOS-06
    public async Task<IActionResult> OnPostDraftAsync(int personId, string activity)
    {
        await Load();
        PersonId = personId;
        Selected = People.FirstOrDefault(p => p.Id == personId);
        if (Selected is null) return Back("/Social", "Kişi bulunamadı.", "err");
        var (text, usedAi, note) = await Assistant.DraftMessage(Selected, activity);
        DraftText = text; DraftFromAi = usedAi; DraftNote = note;
        SelectedDates = await Db.ImportantDates.Where(d => d.PersonId == personId).ToListAsync();
        return Page();
    }
}
