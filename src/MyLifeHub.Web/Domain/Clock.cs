namespace MyLifeHub.Web.Domain;

/// <summary>Zaman kaynağı. Test ve demo için sabitlenebilir (NFR-YER-01: varsayılan Europe/Istanbul).</summary>
public interface IClock
{
    TimeZoneInfo TimeZone { get; }
    DateTime LocalNow { get; }
    DateOnly Today => DateOnly.FromDateTime(LocalNow);
    DateTime ToLocal(DateTime utc, TimeZoneInfo? tz = null);
    DateTime ToUtc(DateTime local, TimeZoneInfo? tz = null);
}

public sealed class SystemClock : IClock
{
    private readonly DateTime? _fixedLocal;
    public TimeZoneInfo TimeZone { get; }

    public SystemClock(string timeZoneId = "Europe/Istanbul", DateTime? fixedLocalNow = null)
    {
        TimeZone = ResolveTimeZone(timeZoneId);
        _fixedLocal = fixedLocalNow;
    }

    public bool IsFixed => _fixedLocal is not null;

    public DateTime LocalNow => _fixedLocal ??TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZone);

    public DateTime ToLocal(DateTime utc, TimeZoneInfo? tz = null) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), tz ?? TimeZone);

    public DateTime ToUtc(DateTime local, TimeZoneInfo? tz = null) =>
        TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), tz ?? TimeZone);

    public static TimeZoneInfo ResolveTimeZone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (TimeZoneNotFoundException)
        {
            // Windows sistemlerinde IANA kimliği ICU yoksa bulunamayabilir.
            return TimeZoneInfo.FindSystemTimeZoneById("Turkey Standard Time");
        }
    }
}
