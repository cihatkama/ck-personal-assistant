using System.Globalization;
using System.Text.RegularExpressions;

namespace MyLifeHub.Web.Domain;

public sealed record ParsedCommand(DateOnly? Date, TimeOnly? Time, string Title, int? DurationMinutes);

public sealed record DateRange(DateOnly Start, DateOnly End, string Label)
{
    public bool Contains(DateOnly d) => d >= Start && d <= End;
}

/// <summary>
/// Türkçe komuttaki göreli tarih/saat çözümleme (FR-TAK-03) ve
/// "geçen yaz" gibi dönem ifadeleri (FR-BIL-04).
/// </summary>
public static class TurkishDateParser
{
    private static readonly CultureInfo Tr = new("tr-TR");

    private static readonly Dictionary<string, DayOfWeek> Days = new()
    {
        ["pazartesi"] = DayOfWeek.Monday, ["sali"] = DayOfWeek.Tuesday, ["carsamba"] = DayOfWeek.Wednesday,
        ["persembe"] = DayOfWeek.Thursday, ["cuma"] = DayOfWeek.Friday, ["cumartesi"] = DayOfWeek.Saturday,
        ["pazar"] = DayOfWeek.Sunday,
    };

    private static readonly Dictionary<string, int> Months = new()
    {
        ["ocak"] = 1, ["subat"] = 2, ["mart"] = 3, ["nisan"] = 4, ["mayis"] = 5, ["haziran"] = 6,
        ["temmuz"] = 7, ["agustos"] = 8, ["eylul"] = 9, ["ekim"] = 10, ["kasim"] = 11, ["aralik"] = 12,
    };

    /// <summary>Küçük harfe çevirir ve Türkçe karakterleri ASCII'ye indirger (eşleştirme için).</summary>
    public static string Fold(string s)
    {
        var lower = s.ToLower(Tr);
        return lower.Replace('ı', 'i').Replace('ğ', 'g').Replace('ü', 'u').Replace('ş', 's')
                    .Replace('ö', 'o').Replace('ç', 'c').Replace('â', 'a').Replace('î', 'i').Replace('û', 'u')
                    .Replace('’', '\'');
    }

    private static readonly Regex TimeRx = new(
        @"(?:saat\s+)?\b(?<h>[01]?\d|2[0-3])\s*[.:]\s*(?<m>[0-5]\d)\b(?:'?(?:te|ta|de|da|e|a))?|(?:saat\s+)(?<h2>[01]?\d|2[0-3])\b(?:'?(?:te|ta|de|da))?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex DurationRx = new(@"(?<n>\d+)\s*(?<u>dakika|dk|saat)\s*(?:suren|boyunca)?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex NumericDateRx = new(@"\b(?<d>[0-3]?\d)[./](?<mo>[01]?\d)[./](?<y>\d{4})\b");
    private static readonly Regex TextDateRx = new(@"\b(?<d>[0-3]?\d)\s+(?<mo>ocak|subat|mart|nisan|mayis|haziran|temmuz|agustos|eylul|ekim|kasim|aralik)(?:\s+(?<y>\d{4}))?\b");

    public static ParsedCommand ParseEventCommand(string input, DateOnly today, TimeOnly? nowTime = null)
    {
        var text = input.Trim();
        var folded = Fold(text);
        DateOnly? date = null;
        TimeOnly? time = null;
        int? duration = null;
        var removals = new List<string>();

        // Saat
        var tm = TimeRx.Match(folded);
        if (tm.Success)
        {
            var hs = tm.Groups["h"].Success ? tm.Groups["h"].Value : tm.Groups["h2"].Value;
            var ms = tm.Groups["m"].Success ? tm.Groups["m"].Value : "0";
            time = new TimeOnly(int.Parse(hs), int.Parse(ms));
            removals.Add(tm.Value);
        }

        // Süre
        var dm = DurationRx.Match(folded);
        if (dm.Success && !(tm.Success && tm.Index == dm.Index))
        {
            var n = int.Parse(dm.Groups["n"].Value);
            duration = dm.Groups["u"].Value.StartsWith("saat") ? n * 60 : n;
            removals.Add(dm.Value);
        }

        // Tarih
        var nd = NumericDateRx.Match(folded);
        var td = TextDateRx.Match(folded);
        if (nd.Success)
        {
            date = new DateOnly(int.Parse(nd.Groups["y"].Value), int.Parse(nd.Groups["mo"].Value), int.Parse(nd.Groups["d"].Value));
            removals.Add(nd.Value);
        }
        else if (td.Success)
        {
            var month = Months[td.Groups["mo"].Value];
            var day = int.Parse(td.Groups["d"].Value);
            var year = td.Groups["y"].Success ? int.Parse(td.Groups["y"].Value) : today.Year;
            var candidate = new DateOnly(year, month, Math.Min(day, DateTime.DaysInMonth(year, month)));
            if (!td.Groups["y"].Success && candidate < today) candidate = candidate.AddYears(1);
            date = candidate;
            removals.Add(td.Value);
        }
        else
        {
            foreach (var (word, offset) in new[] { ("obur gun", 2), ("ertesi gun", 1), ("bugun", 0), ("yarin", 1) })
            {
                if (folded.Contains(word)) { date = today.AddDays(offset); removals.Add(word); break; }
            }

            if (date is null)
            {
                var next = folded.Contains("haftaya") || folded.Contains("gelecek");
                foreach (var (name, dow) in Days.OrderByDescending(k => k.Key.Length))
                {
                    var wm = Regex.Match(folded, $@"\b{name}(?:'?(?:ya|ye|da|de|ta|te|ki))?\b");
                    if (!wm.Success) continue;
                    var delta = ((int)dow - (int)today.DayOfWeek + 7) % 7;
                    if (delta == 0)
                    {
                        var passed = time is null || (nowTime is { } nt && time.Value <= nt);
                        if (passed || next) delta = 7;
                    }
                    else if (next && delta < 7 && (int)today.DayOfWeek != 0)
                    {
                        // "haftaya cuma": bir sonraki takvim haftasının ilgili günü
                        var mondayThis = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
                        var targetOffset = ((int)dow + 6) % 7;
                        delta = mondayThis.AddDays(7 + targetOffset).DayNumber - today.DayNumber;
                    }
                    date = today.AddDays(delta);
                    removals.Add(wm.Value);
                    if (next) removals.Add(folded.Contains("haftaya") ? "haftaya" : "gelecek");
                    break;
                }

                if (date is null && folded.Contains("haftaya"))
                {
                    date = today.AddDays(7);
                    removals.Add("haftaya");
                }
            }
        }

        var title = ExtractTitle(text, removals);
        return new ParsedCommand(date, time, title, duration);
    }

    private static string ExtractTitle(string original, List<string> removalsFolded)
    {
        // Fold, uzunluğu koruyan 1-1 dönüşümdür (karakter sayısı değişmez); konumlar orijinale eşlenir.
        var folded = Fold(original);
        if (folded.Length != original.Length) return Capitalize(original.Trim());
        var chars = original.ToCharArray();
        foreach (var r in removalsFolded.OrderByDescending(r => r.Length))
        {
            var idx = folded.IndexOf(r, StringComparison.Ordinal);
            if (idx < 0) continue;
            for (var i = idx; i < idx + r.Length; i++) chars[i] = ' ';
            folded = Fold(new string(chars));
        }
        var rest = Regex.Replace(new string(chars), @"\s+", " ").Trim(' ', ',', '.', '-');
        rest = Regex.Replace(rest, @"^(?:saat|için)\s+", "", RegexOptions.IgnoreCase);
        return string.IsNullOrWhiteSpace(rest) ? "Etkinlik" : Capitalize(rest);
    }

    private static string Capitalize(string s) =>
        s.Length == 0 ? s : char.ToUpper(s[0], Tr) + s[1..];

    /// <summary>"Geçen yaz": sorgu anında tamamlanmış en yakın 1 Haziran–31 Ağustos dönemi (FR-BIL-04).</summary>
    public static DateRange? ResolveRange(string input, DateOnly today)
    {
        var f = Fold(input);

        var yearMatch = Regex.Match(f, @"\b(20\d{2})\b");
        var explicitYear = yearMatch.Success ? int.Parse(yearMatch.Value) : (int?)null;

        DateRange Season(string name, int startMonth, int startDay, int endMonth, int endDay, bool crossesYear = false)
        {
            if (explicitYear is { } ey)
                return crossesYear
                    ? new DateRange(new DateOnly(ey, startMonth, startDay), new DateOnly(ey + 1, endMonth, endDay), $"{name} {ey}")
                    : new DateRange(new DateOnly(ey, startMonth, startDay), new DateOnly(ey, endMonth, endDay), $"{name} {ey}");
            // En yakın tamamlanmış dönem
            var y = today.Year;
            DateRange Build(int yr) => crossesYear
                ? new DateRange(new DateOnly(yr, startMonth, startDay), new DateOnly(yr + 1, endMonth, endDay), $"{name} {yr}")
                : new DateRange(new DateOnly(yr, startMonth, startDay), new DateOnly(yr, endMonth, endDay), $"{name} {yr}");
            var r = Build(y);
            while (r.End >= today) r = Build(--y);
            return r;
        }

        if (f.Contains("gecen yaz")) return Season("Yaz", 6, 1, 8, 31);
        if (f.Contains("gecen kis")) return Season("Kış", 12, 1, 2, DateTime.IsLeapYear(today.Year) ? 29 : 28, crossesYear: true);
        if (f.Contains("gecen ilkbahar") || f.Contains("gecen bahar")) return Season("İlkbahar", 3, 1, 5, 31);
        if (f.Contains("gecen sonbahar")) return Season("Sonbahar", 9, 1, 11, 30);

        if (f.Contains("gecen yil"))
            return new DateRange(new DateOnly(today.Year - 1, 1, 1), new DateOnly(today.Year - 1, 12, 31), $"{today.Year - 1}");
        if (f.Contains("gecen ay"))
        {
            var first = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
            return new DateRange(first, first.AddMonths(1).AddDays(-1), first.ToString("MMMM yyyy", Tr));
        }
        if (f.Contains("gecen hafta"))
        {
            var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7) - 7);
            return new DateRange(monday, monday.AddDays(6), "Geçen hafta");
        }

        // Açık ay + yıl ("Temmuz 2026") veya yalnızca yıl ("2025'teki")
        foreach (var (name, num) in Months)
        {
            var m = Regex.Match(f, $@"\b{name}\b(?:\s+(?<y>20\d{{2}}))?");
            if (m.Success && m.Groups["y"].Success)
            {
                var y = int.Parse(m.Groups["y"].Value);
                var first = new DateOnly(y, num, 1);
                return new DateRange(first, first.AddMonths(1).AddDays(-1), first.ToString("MMMM yyyy", Tr));
            }
        }
        if (explicitYear is { } yr2)
            return new DateRange(new DateOnly(yr2, 1, 1), new DateOnly(yr2, 12, 31), yr2.ToString());

        return null;
    }
}
