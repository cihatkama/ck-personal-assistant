namespace MyLifeHub.Web.Domain;

/// <summary>
/// NFR-GIZ-01: Harici yapay zekâ sağlayıcısına yalnızca kullanıcının onayladığı ve işlem için
/// gereken alanlar iletilir. Tam CV, finans ekstresi ve aile özel notları bu aktarımın dışındadır.
/// Sağlayıcıya giden her veri bu allow-list üzerinden geçer.
/// </summary>
public enum AiPurpose
{
    /// <summary>Takvim komutu: yalnızca kullanıcının yazdığı komut metni.</summary>
    ParseCommand,
    /// <summary>Arşiv sorgusu: soru + yalnızca arama ile bulunan kayıtların başlık/tarih/yer/özet alanları.</summary>
    ArchiveAnswer,
    /// <summary>Mesaj taslağı: kişinin adı + ilişki türü + etkinlik; özel notlar hariç.</summary>
    MessageDraft,
    /// <summary>Site taslağı: kullanıcının paylaşılabilir işaretlediği kaydın alanları.</summary>
    SiteDraft,
    /// <summary>Ziyaretçi sohbeti: yalnızca yayımlanmış (herkese açık) profil içeriği.</summary>
    VisitorChat,
    /// <summary>Modüller arası karmaşık soru (FR-BIL-09): yalnızca özet bağlam alanları. Ekstre satırları ve özel notlar yok.</summary>
    Assistant,
}

public sealed record AiField(string Name, string Value);

public static class AiPayload
{
    private static readonly Dictionary<AiPurpose, HashSet<string>> Allowed = new()
    {
        [AiPurpose.ParseCommand] = new() { "command", "today", "timezone" },
        [AiPurpose.ArchiveAnswer] = new() { "question", "today", "record.id", "record.title", "record.type", "record.start", "record.end", "record.place", "record.summary" },
        [AiPurpose.MessageDraft] = new() { "person.name", "person.relation", "activity", "tone" },
        [AiPurpose.SiteDraft] = new() { "record.title", "record.date", "record.place", "record.summary", "record.link" },
        [AiPurpose.Assistant] = new() { "question", "today", "context.events", "context.dates", "context.subscriptions", "context.archive", "context.budget" },
        [AiPurpose.VisitorChat] =new() { "question", "profile.name", "profile.title", "profile.bio", "profile.experience", "profile.skills", "profile.works", "profile.contact" },
    };

    /// <summary>Allow-list dışındaki alanlar sessizce atılır; yük bu haliyle sağlayıcıya gider.</summary>
    public static IReadOnlyList<AiField> Minimize(AiPurpose purpose, IEnumerable<AiField> fields) =>
        fields.Where(f => Allowed[purpose].Contains(f.Name) && !string.IsNullOrWhiteSpace(f.Value)).ToList();

    public static string Render(IEnumerable<AiField> fields) =>
        string.Join("\n", fields.Select(f => $"{f.Name}: {f.Value}"));
}
