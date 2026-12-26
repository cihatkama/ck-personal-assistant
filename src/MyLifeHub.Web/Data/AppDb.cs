using Microsoft.EntityFrameworkCore;

namespace MyLifeHub.Web.Data;

/// <summary>Geçerli kullanıcı. Oturum yoksa null (anonim).</summary>
public interface ICurrentUser
{
    int? UserId { get; }
}

public sealed class FixedUser : ICurrentUser
{
    public FixedUser(int? id) => UserId = id;
    public int? UserId { get; }
}

public class AppDb : DbContext
{
    private readonly ICurrentUser _user;

    public AppDb(DbContextOptions<AppDb> options, ICurrentUser user) : base(options) => _user = user;

    /// <summary>Global sorgu filtresinin kullandığı değer. -1 hiçbir kayıtla eşleşmez (anonim erişim özel veriye ulaşamaz).</summary>
    public int CurrentUserId => _user.UserId ?? -1;

    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<CvDocument> CvDocuments => Set<CvDocument>();
    public DbSet<Profile> Profiles => Set<Profile>();
    public DbSet<SiteWork> SiteWorks => Set<SiteWork>();
    public DbSet<SiteSuggestion> SiteSuggestions => Set<SiteSuggestion>();
    public DbSet<SiteState> SiteStates => Set<SiteState>();
    public DbSet<PublishedVersion> PublishedVersions => Set<PublishedVersion>();
    public DbSet<FinanceAccount> Accounts => Set<FinanceAccount>();
    public DbSet<ImportBatch> ImportBatches => Set<ImportBatch>();
    public DbSet<Transaction> Transactions => Set<Transaction>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<Budget> Budgets => Set<Budget>();
    public DbSet<Person> People => Set<Person>();
    public DbSet<ImportantDate> ImportantDates => Set<ImportantDate>();
    public DbSet<MeetingNote> MeetingNotes => Set<MeetingNote>();
    public DbSet<CalendarEvent> Events => Set<CalendarEvent>();
    public DbSet<Reminder> Reminders => Set<Reminder>();
    public DbSet<KnowledgeItem> Knowledge => Set<KnowledgeItem>();
    public DbSet<KnowledgeFile> KnowledgeFiles => Set<KnowledgeFile>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<AppUser>().HasIndex(u => u.Email).IsUnique();

        // NFR-GUV-01: IOwned olan her varlık, istek sahibine göre süzülür.
        b.Entity<CvDocument>().HasQueryFilter(e => e.UserId == CurrentUserId);
        b.Entity<Profile>().HasQueryFilter(e => e.UserId == CurrentUserId);
        b.Entity<SiteWork>().HasQueryFilter(e => e.UserId == CurrentUserId);
        b.Entity<SiteSuggestion>().HasQueryFilter(e => e.UserId == CurrentUserId);
        b.Entity<SiteState>().HasQueryFilter(e => e.UserId == CurrentUserId);
        b.Entity<PublishedVersion>().HasQueryFilter(e => e.UserId == CurrentUserId);
        b.Entity<FinanceAccount>().HasQueryFilter(e => e.UserId == CurrentUserId);
        b.Entity<ImportBatch>().HasQueryFilter(e => e.UserId == CurrentUserId);
        b.Entity<Transaction>().HasQueryFilter(e => e.UserId == CurrentUserId);
        b.Entity<Subscription>().HasQueryFilter(e => e.UserId == CurrentUserId);
        b.Entity<Budget>().HasQueryFilter(e => e.UserId == CurrentUserId);
        b.Entity<Person>().HasQueryFilter(e => e.UserId == CurrentUserId);
        b.Entity<ImportantDate>().HasQueryFilter(e => e.UserId == CurrentUserId);
        b.Entity<MeetingNote>().HasQueryFilter(e => e.UserId == CurrentUserId);
        b.Entity<CalendarEvent>().HasQueryFilter(e => e.UserId == CurrentUserId);
        b.Entity<Reminder>().HasQueryFilter(e => e.UserId == CurrentUserId);
        b.Entity<KnowledgeItem>().HasQueryFilter(e => e.UserId == CurrentUserId);
        b.Entity<KnowledgeFile>().HasQueryFilter(e => e.UserId == CurrentUserId);

        b.Entity<SiteState>().HasIndex(s => s.Slug).IsUnique();
        b.Entity<SiteState>().HasIndex(s => s.UserId).IsUnique();
        b.Entity<Profile>().HasIndex(p => p.UserId).IsUnique();
        b.Entity<PublishedVersion>().HasIndex(v => new { v.UserId, v.IdempotencyKey }).IsUnique();

        // FR-FIN-02: aynı hesapta aynı işlem parmak izi ikinci kez yazılamaz.
        b.Entity<Transaction>().HasIndex(t => new { t.AccountId, t.Fingerprint }).IsUnique();
        b.Entity<ImportBatch>().HasIndex(i => new { i.AccountId, i.FileHash }).IsUnique();

        // FR-TAK-07: aynı harici etkinlik aynı kimlikle kopyalanmaz.
        b.Entity<CalendarEvent>().HasIndex(e => new { e.UserId, e.ExternalSource, e.ExternalId }).IsUnique();
        // FR-TAK-06: aynı etkinlik arşive ikinci kez bağlanınca kopya oluşmaz.
        b.Entity<KnowledgeItem>().HasIndex(k => new { k.UserId, k.ArchivedFromEventKey }).IsUnique();

        b.Entity<Transaction>().Property(t => t.Amount).HasConversion<double>();
        b.Entity<Subscription>().Property(t => t.Amount).HasConversion<double>();
        b.Entity<Budget>().Property(t => t.MonthlyLimit).HasConversion<double>();
    }

    /// <summary>Yeni eklenen IOwned kayıtlarına sahibi otomatik yazar; başka kullanıcı adına kayıt oluşturulamaz.</summary>
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampOwner();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    {
        StampOwner();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
    }

    private void StampOwner()
    {
        foreach (var e in ChangeTracker.Entries<IOwned>())
        {
            if (e.State == EntityState.Added && e.Entity.UserId == 0 && _user.UserId is { } id)
                e.Entity.UserId = id;
            if (e.State == EntityState.Modified && e.Property(nameof(IOwned.UserId)).IsModified)
                throw new InvalidOperationException("Kayıt sahibi değiştirilemez.");
        }
    }
}
