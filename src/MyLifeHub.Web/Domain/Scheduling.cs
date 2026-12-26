namespace MyLifeHub.Web.Domain;

public readonly record struct TimeSlot(DateTime Start, DateTime End)
{
    public TimeSpan Duration => End - Start;

    /// <summary>Yarı açık aralık: 16.00'da biten ile 16.00'da başlayan çakışmaz (FR-TAK-04).</summary>
    public bool Overlaps(TimeSlot other) => Start < other.End && other.Start < End;
}

public static class Scheduling
{
    public static IReadOnlyList<TimeSlot> FindConflicts(TimeSlot candidate, IEnumerable<TimeSlot> busy) =>
        busy.Where(candidate.Overlaps).OrderBy(b => b.Start).ToList();

    /// <summary>Verilen süreye uygun, dolu aralıklarla çakışmayan ilk boş aralığı bulur.</summary>
    public static TimeSlot? SuggestAlternative(
        TimeSlot candidate, IEnumerable<TimeSlot> busy,
        TimeOnly dayStart, TimeOnly dayEnd, int searchDays = 7, int stepMinutes = 30)
    {
        var busyList = busy.OrderBy(b => b.Start).ToList();
        var duration = candidate.Duration;
        var day = DateOnly.FromDateTime(candidate.Start);
        // Önce aynı gün adayın başlangıcından sonra, sonra sonraki günler.
        for (var d = 0; d < searchDays; d++)
        {
            var date = day.AddDays(d);
            var from = d == 0 ? candidate.Start.AddMinutes(stepMinutes) : date.ToDateTime(dayStart);
            var cursor = RoundUp(from, stepMinutes);
            var limit = date.ToDateTime(dayEnd);
            while (cursor + duration <= limit)
            {
                var slot = new TimeSlot(cursor, cursor + duration);
                var hit = busyList.FirstOrDefault(b => b.Overlaps(slot));
                if (hit == default) return slot;
                cursor = RoundUp(hit.End, stepMinutes);
            }
        }
        return null;
    }

    /// <summary>Belirli bir gün için boş aralıkları (en az verilen süre kadar) listeler.</summary>
    public static IReadOnlyList<TimeSlot> FreeSlots(
        DateOnly date, IEnumerable<TimeSlot> busy, TimeOnly dayStart, TimeOnly dayEnd,
        int durationMinutes = 60, int stepMinutes = 30)
    {
        var busyList = busy.OrderBy(b => b.Start).ToList();
        var result = new List<TimeSlot>();
        var cursor = date.ToDateTime(dayStart);
        var limit = date.ToDateTime(dayEnd);
        var span = TimeSpan.FromMinutes(durationMinutes);
        while (cursor + span <= limit)
        {
            var slot = new TimeSlot(cursor, cursor + span);
            if (!busyList.Any(b => b.Overlaps(slot))) result.Add(slot);
            cursor = cursor.AddMinutes(stepMinutes);
        }
        return result;
    }

    /// <summary>Hatırlatma zamanı güncel etkinlik başlangıcına göre türetilir (FR-TAK-05).</summary>
    public static DateTime ReminderTime(DateTime eventStart, int minutesBefore) => eventStart.AddMinutes(-minutesBefore);

    private static DateTime RoundUp(DateTime t, int stepMinutes)
    {
        var ticks = TimeSpan.FromMinutes(stepMinutes).Ticks;
        var rem = t.Ticks % ticks;
        return rem == 0 ? t : new DateTime(t.Ticks + (ticks - rem), t.Kind);
    }
}

public static class Recurrence
{
    /// <summary>Önemli günün [from, to] aralığındaki oluşumları. Yıllık olan her yıl aynı tarihte, tek seferlik yalnızca bir kez.</summary>
    public static IEnumerable<DateOnly> Occurrences(DateOnly baseDate, bool yearly, DateOnly from, DateOnly to)
    {
        if (!yearly)
        {
            if (baseDate >= from && baseDate <= to) yield return baseDate;
            yield break;
        }
        for (var y = from.Year; y <= to.Year; y++)
        {
            if (y < baseDate.Year) continue;
            var day = baseDate.Month == 2 && baseDate.Day == 29 && !DateTime.IsLeapYear(y) ? 28 : baseDate.Day;
            var d = new DateOnly(y, baseDate.Month, day);
            if (d >= from && d <= to) yield return d;
        }
    }
}
