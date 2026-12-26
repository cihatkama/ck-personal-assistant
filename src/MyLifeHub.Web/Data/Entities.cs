namespace MyLifeHub.Web.Data;

/// <summary>Kullanıcıya ait her kaydın taşıdığı sahiplik alanı (NFR-GUV-01).</summary>
public interface IOwned { int UserId { get; set; } }

public class AppUser
{
    public int Id { get; set; }
    public string Email { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string TimeZoneId { get; set; } = "Europe/Istanbul";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

// ---------- Modül 1: Web sitesi ----------

public class CvDocument : IOwned
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public byte[] Bytes { get; set; } = Array.Empty<byte>();
    public string ExtractedText { get; set; } = "";
    public DateTime UploadedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Düzenlenebilir profil taslağı. Herkese açık içerik yalnızca yayımlanmış sürüm anlık görüntüsünden gelir.</summary>
public class Profile : IOwned
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string FullName { get; set; } = "";
    public string Title { get; set; } = "";
    public string Bio { get; set; } = "";
    public string Education { get; set; } = "";      // satır satır
    public string Experience { get; set; } = "";     // satır satır
    public string Skills { get; set; } = "";         // virgülle ayrılmış
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";          // özel: yayımlanmaz
    public string HomeAddress { get; set; } = "";    // özel: yayımlanmaz
    public bool ContactSectionOpen { get; set; }
    public bool PublishPhoneAndAddress { get; set; }
    public int? SourceCvId { get; set; }
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}

public class SiteWork : IOwned
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Date { get; set; } = "";
    public string Link { get; set; } = "";
    public bool Selected { get; set; }
    public int? SourceKnowledgeItemId { get; set; }
}

public enum SuggestionStatus { Pending, Applied, Dismissed }

public class SiteSuggestion : IOwned
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int SourceKnowledgeItemId { get; set; }
    public string SourceTitle { get; set; } = "";
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public string Link { get; set; } = "";
    public SuggestionStatus Status { get; set; }
}

public class SiteState : IOwned
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string Slug { get; set; } = "";
    public int? LiveVersionId { get; set; }   // null: yayında değil
}

public class PublishedVersion : IOwned
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int Number { get; set; }
    public string SnapshotJson { get; set; } = "";
    public string PublicCvText { get; set; } = "";
    public string IdempotencyKey { get; set; } = "";
    public DateTime PublishedUtc { get; set; } = DateTime.UtcNow;
}

// ---------- Modül 2: Finans ----------

public class FinanceAccount : IOwned
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string Name { get; set; } = "";
}

public class ImportBatch : IOwned
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int AccountId { get; set; }
    public string FileName { get; set; } = "";
    public string FileHash { get; set; } = "";
    public int InsertedCount { get; set; }
    public int SkippedDuplicateCount { get; set; }
    public DateTime ImportedUtc { get; set; } = DateTime.UtcNow;
}

public class Transaction : IOwned
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int AccountId { get; set; }
    public int? BatchId { get; set; }
    public DateOnly Date { get; set; }
    public string Description { get; set; } = "";
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "TRY";
    public string Category { get; set; } = "Diğer";
    public string Fingerprint { get; set; } = "";
}

public enum SubscriptionStatus { Suggested, Active, Cancelled, Ended }

public class Subscription : IOwned
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string Name { get; set; } = "";
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "TRY";
    public DateOnly? RenewalDate { get; set; }
    public SubscriptionStatus Status { get; set; } = SubscriptionStatus.Active;
    public int RemindDaysBefore { get; set; } = 3;
    public string ProviderKey { get; set; } = "";
    public bool AmountAnomaly { get; set; }
}

public class Budget : IOwned
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string Category { get; set; } = "";
    public decimal MonthlyLimit { get; set; }
    public string Currency { get; set; } = "TRY";
}

// ---------- Modül 3: Aile ve sosyal yaşam ----------

public class Person : IOwned
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string Name { get; set; } = "";
    public string Relation { get; set; } = "";
    public string PrivateNotes { get; set; } = "";
    public bool Archived { get; set; }
}

public class ImportantDate : IOwned
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int? PersonId { get; set; }
    public string Title { get; set; } = "";
    public DateOnly Date { get; set; }
    public TimeOnly? Time { get; set; }
    public string Place { get; set; } = "";
    public bool Yearly { get; set; }
    public int RemindDaysBefore { get; set; } = 7;
}

public class MeetingNote : IOwned
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int PersonId { get; set; }
    public int? EventId { get; set; }
    public string Note { get; set; } = "";
    public DateOnly Date { get; set; }
}

// ---------- Modül 4: Takvim ----------

public static class EventCategories
{
    public const string Work = "İş", Family = "Aile", Personal = "Kişisel";
    public static readonly string[] All = { Work, Family, Personal };
}

public class CalendarEvent : IOwned
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string Title { get; set; } = "";
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public string Category { get; set; } = EventCategories.Personal;
    public string Place { get; set; } = "";
    public string Notes { get; set; } = "";
    public int? ReminderMinutesBefore { get; set; }
    public int? PersonId { get; set; }
    public string? ExternalSource { get; set; }
    public string? ExternalId { get; set; }
    public bool Completed { get; set; }
}

public enum ReminderKind { Event, Subscription, ImportantDate }

public class Reminder : IOwned
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public ReminderKind Kind { get; set; }
    public int RefId { get; set; }
    public DateTime FireAtUtc { get; set; }
    public string Message { get; set; } = "";
    public bool Cancelled { get; set; }
    public bool Fired { get; set; }
    public bool Read { get; set; }
    public string LinkUrl { get; set; } = "";
}

// ---------- Modül 5: Kişisel bilgi merkezi ----------

public enum KnowledgeKind { Activity, Document, Note, Link }

public class KnowledgeItem : IOwned
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public KnowledgeKind Kind { get; set; }
    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Body { get; set; } = "";
    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public string Place { get; set; } = "";
    public string Collection { get; set; } = "";
    public string Url { get; set; } = "";
    public bool Favorite { get; set; }
    public bool Shareable { get; set; }
    public int? EventId { get; set; }
    public int? PersonId { get; set; }
    public int? ParentItemId { get; set; }          // belge/not -> aktivite ilişkisi
    public string? ArchivedFromEventKey { get; set; } // tekrar bağlamada kopya oluşmasını önler
    public string SearchText { get; set; } = "";     // arama dizini (silinince kayıtla birlikte gider)
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public class KnowledgeFile : IOwned
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int ItemId { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public byte[] Bytes { get; set; } = Array.Empty<byte>();
    public string ExtractedText { get; set; } = "";   // metin katmanı veya OCR çıktısı
    public string PagesText { get; set; } = "";       // sayfa sayfa, \f ile ayrılmış
    public bool FromOcr { get; set; }
}
