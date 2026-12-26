using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;
using MyLifeHub.Web.Data;
using MyLifeHub.Web.Domain;
using MyLifeHub.Web.Services;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;

Directory.CreateDirectory(Path.Combine(builder.Environment.ContentRootPath, "App_Data"));
var dbPath = cfg["Database:Path"] ?? Path.Combine(builder.Environment.ContentRootPath, "App_Data", "mylife.db");

builder.Services.AddRazorPages(o =>
{
    o.Conventions.AuthorizeFolder("/");
    o.Conventions.AllowAnonymousToFolder("/Account");
    o.Conventions.AllowAnonymousToFolder("/Public");
    o.Conventions.AllowAnonymousToPage("/Error");
});
builder.Services.AddHttpContextAccessor();
builder.Services.AddMemoryCache();
builder.Services.AddAntiforgery(o => o.HeaderName = "RequestVerificationToken");

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.LoginPath = "/Account/Login";
        o.AccessDeniedPath = "/Account/Login";
        o.Cookie.Name = "mylife.auth";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.ExpireTimeSpan = TimeSpan.FromHours(12);
        o.SlidingExpiration = true;
        // Çerezdeki kullanıcı bu veritabanında yoksa (DB sıfırlandı, başka bir çalıştırmadan kalan çerez vb.)
        // oturum geçersiz sayılır; sayfalar 500 vermek yerine giriş sayfasına yönlenir.
        o.Events.OnValidatePrincipal = async ctx =>
        {
            var idText = ctx.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            var email = ctx.Principal?.FindFirstValue(ClaimTypes.Email);
            var db = ctx.HttpContext.RequestServices.GetRequiredService<AppDb>();
            var ok = int.TryParse(idText, out var uid) &&
                     await db.Users.AsNoTracking().AnyAsync(u => u.Id == uid && u.Email == email);
            if (!ok)
            {
                ctx.RejectPrincipal();
                await Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions
                    .SignOutAsync(ctx.HttpContext, CookieAuthenticationDefaults.AuthenticationScheme);
            }
        };
        // API istekleri yönlendirme yerine 401 almalı
        o.Events.OnRedirectToLogin = ctx =>
        {
            if (ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/files"))
                ctx.Response.StatusCode = 401;
            else ctx.Response.Redirect(ctx.RedirectUri);
            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization();

// Zaman: varsayılan Europe/Istanbul; geliştirmede prototip tarihine sabitlenebilir (Clock:FixedLocalNow).
builder.Services.AddSingleton<IClock>(_ =>
    new SystemClock(cfg["Clock:TimeZone"] ?? "Europe/Istanbul",
        DateTime.TryParse(cfg["Clock:FixedLocalNow"], System.Globalization.CultureInfo.InvariantCulture, out var fixedNow) ? fixedNow : null));

builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
builder.Services.AddDbContext<AppDb>(o => o.UseSqlite($"Data Source={dbPath}"));
builder.Services.AddScoped<UserContext>();
builder.Services.AddScoped<ReminderService>();
builder.Services.AddScoped<KnowledgeService>();
builder.Services.AddScoped<SiteService>();
builder.Services.AddScoped<FinanceService>();
builder.Services.AddScoped<CalendarService>();
builder.Services.AddScoped<AssistantService>();
builder.Services.AddHttpClient<IAiClient, AnthropicClient>();
builder.Services.AddHostedService<BackupService>();

builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 25 * 1024 * 1024);
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o => o.MultipartBodyLengthLimit = 25 * 1024 * 1024);

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    await db.Database.EnsureCreatedAsync();
}
if (cfg.GetValue<bool>("Demo:Seed"))
    await Seed.Run(app.Services, cfg["Demo:Password"] ?? "Demo1234!");

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["X-Frame-Options"] = "SAMEORIGIN";
    ctx.Response.Headers["Referrer-Policy"] = "same-origin";
    await next();
});

var tr = new RequestLocalizationOptions
{
    DefaultRequestCulture = new RequestCulture("tr-TR"),
    SupportedCultures = new[] { new System.Globalization.CultureInfo("tr-TR") },
    SupportedUICultures = new[] { new System.Globalization.CultureInfo("tr-TR") },
};
tr.RequestCultureProviders.Clear();
app.UseRequestLocalization(tr);

app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

// ---- Dosya indirme/önizleme: sahiplik global sorgu filtresiyle doğrulanır (NFR-GUV-01) ----
app.MapGet("/files/knowledge/{id:int}", async (int id, AppDb db) =>
{
    var f = await db.KnowledgeFiles.FirstOrDefaultAsync(x => x.Id == id);
    return f is null ? Results.NotFound() : Results.File(f.Bytes, f.ContentType, enableRangeProcessing: true);
}).RequireAuthorization();

app.MapGet("/files/cv/{id:int}", async (int id, AppDb db) =>
{
    var f = await db.CvDocuments.FirstOrDefaultAsync(x => x.Id == id);
    return f is null ? Results.NotFound() : Results.File(f.Bytes, f.ContentType, f.FileName);
}).RequireAuthorization();

// Yayıma özel CV: yalnızca yayında olan sitenin onaylı sürümünden üretilir.
app.MapGet("/p/{slug}/cv", async (string slug, SiteService site) =>
{
    var (view, _) = await site.GetLive(slug);
    if (view is null) return Results.NotFound();
    var bytes = SiteService.BuildPublicCvDocx(view.Profile);
    return Results.File(bytes, "application/vnd.openxmlformats-officedocument.wordprocessingml.document", $"{slug}-cv.docx");
}).AllowAnonymous();

// ---- Asistana sor ----
app.MapPost("/api/assistant", async (HttpContext ctx, IAntiforgery af, AssistantService assistant, AskRequest req) =>
{
    await af.ValidateRequestAsync(ctx);
    return Results.Json(await assistant.Ask(req.Question ?? ""));
}).RequireAuthorization();

// ---- Ziyaretçi sohbeti (FR-WEB-08): yalnızca yayımlanmış içerik kullanılır ----
app.MapPost("/p/{slug}/ask", async (string slug, HttpContext ctx, IAntiforgery af, SiteService site, IAiClient ai, AskRequest req) =>
{
    await af.ValidateRequestAsync(ctx);
    var (view, _) = await site.GetLive(slug);
    if (view is null) return Results.NotFound();
    var q = (req.Question ?? "").Trim();
    if (q.Length == 0 || q.Length > 500) return Results.BadRequest(new { error = "Sorunuzu 1–500 karakter arasında yazın." });
    if (!ai.IsConfigured)
        return Results.Json(new { ok = false, text = "Yapay zekâ asistanı şu an kullanılamıyor. Lütfen sayfadaki bilgilere göz atın." });
    var p = view.Profile;
    var r = await ai.CompleteAsync(AiPurpose.VisitorChat,
        $"Sen {p.FullName} adlı kişinin web sitesindeki asistansın. Yalnızca verilen herkese açık profil bilgilerine dayanarak ziyaretçinin sorusunu Türkçe, kısa ve kibar yanıtla. Bilgi yoksa bilmediğini söyle ve iletişim bölümüne yönlendir. Markdown kullanma, düz metin yaz.",
        new[]
        {
            new AiField("question", q), new AiField("profile.name", p.FullName), new AiField("profile.title", p.Title), new AiField("profile.bio", p.Bio),
            new AiField("profile.experience", string.Join("\n", p.Experience)), new AiField("profile.skills", string.Join(", ", p.Skills)),
            new AiField("profile.works", string.Join("\n", p.Works.Select(w => $"{w.Title}: {w.Summary}"))),
            new AiField("profile.contact", p.ContactOpen ? p.Email : ""),
        });
    return Results.Json(new { ok = r.Ok, text = r.Ok ? r.Text : r.Error });
}).AllowAnonymous();

app.MapPost("/api/reminders/{id:int}/read", async (int id, AppDb db) =>
{
    var r = await db.Reminders.FirstOrDefaultAsync(x => x.Id == id);
    if (r is null) return Results.NotFound();
    r.Read = true; await db.SaveChangesAsync();
    return Results.Ok();
}).RequireAuthorization();

app.MapRazorPages();
app.Run();

public sealed record AskRequest(string? Question);

public partial class Program { }

/// <summary>NFR-SUR-01: günlük yedek; 30 günlük saklama döngüsü sonunda eski yedekler silinir.</summary>
public sealed class BackupService : BackgroundService
{
    private readonly IServiceProvider _sp;
    private readonly IConfiguration _cfg;
    private readonly IWebHostEnvironment _env;
    private readonly ILogger<BackupService> _log;

    public BackupService(IServiceProvider sp, IConfiguration cfg, IWebHostEnvironment env, ILogger<BackupService> log)
    { _sp = sp; _cfg = cfg; _env = env; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!_cfg.GetValue("Backup:Enabled", true)) return;
        while (!ct.IsCancellationRequested)
        {
            try { await RunOnce(); }
            catch (Exception ex) { _log.LogError(ex, "Yedekleme başarısız"); }
            await Task.Delay(TimeSpan.FromHours(6), ct); // gün içinde en çok bir yedek alınır
        }
    }

    public async Task RunOnce()
    {
        var dir = _cfg["Backup:Directory"] ?? Path.Combine(_env.ContentRootPath, "App_Data", "backups");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"mylife-{DateTime.UtcNow:yyyyMMdd}.db");
        if (!File.Exists(file))
        {
            using var scope = _sp.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDb>();
            // Dosya adı sunucu tarafından üretilir (kullanıcı girdisi yok); VACUUM INTO parametre kabul etmez.
#pragma warning disable EF1002
            await db.Database.ExecuteSqlRawAsync($"VACUUM INTO '{file.Replace("'", "''")}'");
#pragma warning restore EF1002
            _log.LogInformation("Yedek alındı: {File}", file);
        }
        var retention = _cfg.GetValue("Backup:RetentionDays", 30);
        foreach (var old in Directory.GetFiles(dir, "mylife-*.db").Where(f => File.GetCreationTimeUtc(f) < DateTime.UtcNow.AddDays(-retention)))
            File.Delete(old);
    }
}
