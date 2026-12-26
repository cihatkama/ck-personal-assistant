using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MyLifeHub.Web.Data;
using MyLifeHub.Web.Domain;
using MyLifeHub.Web.Services;

namespace MyLifeHub.Web.Pages;

public class FinanceModel : AppPage
{
    [BindProperty(SupportsGet = true)] public string? Period { get; set; }     // yyyy-MM
    [BindProperty(SupportsGet = true)] public int? Sub { get; set; }
    [BindProperty(SupportsGet = true)] public bool Tx { get; set; }
    [BindProperty(SupportsGet = true)] public string? Provider { get; set; }

    public int Year { get; set; }
    public int Month { get; set; }
    public List<SpendTx> All { get; set; } = new();
    public IReadOnlyList<MoneyTotal> Totals { get; set; } = Array.Empty<MoneyTotal>();
    public List<(string Label, decimal Net, bool Current)> Trend { get; set; } = new();
    public List<KeyValuePair<string, decimal>> ByCategory { get; set; } = new();
    public List<Subscription> Subs { get; set; } = new();
    public List<Budget> Budgets { get; set; } = new();
    public List<Transaction> MonthTx { get; set; } = new();
    public List<string> Periods { get; set; } = new();
    public PendingImport? Pending { get; set; }

    public async Task OnGetAsync(string? preview)
    {
        await Load();
        if (preview is not null) Pending = Finance.GetPending(preview);
    }

    private async Task Load()
    {
        var today = UC.Today;
        Year = today.Year; Month = today.Month;
        if (Period is { Length: 7 } && DateOnly.TryParse(Period + "-01", out var pd)) { Year = pd.Year; Month = pd.Month; }
        All = await Finance.AllSpend();
        Totals = FinanceCalc.MonthlyTotals(All, Year, Month);
        var tryNet = FinanceCalc.NetByCategory(All, Year, Month);
        ByCategory = tryNet.Where(k => k.Value > 0).OrderByDescending(k => k.Value).ToList();
        for (var i = 2; i >= 0; i--)
        {
            var d = new DateOnly(Year, Month, 1).AddMonths(-i);
            var net = FinanceCalc.MonthlyTotals(All, d.Year, d.Month).FirstOrDefault(t => t.Currency == "TRY")?.Net ?? 0;
            Trend.Add((d.ToString("MMMM", Fmt.Tr), net, i == 0));
        }
        Subs = await Db.Subscriptions.OrderBy(s => s.RenewalDate).ToListAsync();
        Budgets = await Db.Budgets.ToListAsync();
        MonthTx = (await Db.Transactions.ToListAsync()).Where(t => t.Date.Year == Year && t.Date.Month == Month)
            .Where(t => Provider is null || FinanceCalc.ProviderKey(t.Description) == Provider).OrderByDescending(t => t.Date).ToList();
        Periods = All.Select(t => $"{t.Date.Year}-{t.Date.Month:00}").Distinct().OrderByDescending(x => x).ToList();
        if (!Periods.Contains($"{Year}-{Month:00}")) Periods.Insert(0, $"{Year}-{Month:00}");
    }

    public async Task<IActionResult> OnPostUploadAsync(IFormFile? file)
    {
        if (file is null) return Back("/Finance#aktar", "Dosya seçin.", "err");
        using var ms = new MemoryStream(); await file.CopyToAsync(ms);
        var (p, err) = await Finance.PrepareImport(file.FileName, ms.ToArray());
        if (p is null) return Back("/Finance#aktar", err, "err");
        return Redirect($"/Finance?preview={p.Token}#aktar");
    }

    public async Task<IActionResult> OnPostSampleAsync()
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(SampleFiles.SampleStatementCsv());
        var (p, err) = await Finance.PrepareImport("ornek-ekstre.csv", bytes);
        return p is null ? Back("/Finance", err, "err") : Redirect($"/Finance?preview={p.Token}#aktar");
    }

    public async Task<IActionResult> OnPostConfirmAsync(string token)
    {
        try
        {
            var o = await Finance.ConfirmImport(token);
            if (o.FileAlreadyImported) return Back("/Finance", "Bu dosya bu hesaba daha önce aktarılmış; yinelenen işlem oluşturulmadı.", "warn");
            return Back("/Finance", $"{o.Inserted} işlem aktarıldı" + (o.SkippedDuplicates > 0 ? $", {o.SkippedDuplicates} yinelenen satır atlandı." : "."));
        }
        catch (InvalidOperationException ex) { return Back("/Finance", ex.Message, "err"); }
    }

    public async Task<IActionResult> OnPostCategoryAsync(int id, string category)
    {
        var t = await Db.Transactions.FirstOrDefaultAsync(x => x.Id == id);
        if (t is not null && Categorizer.Categories.Contains(category)) { t.Category = category; await Db.SaveChangesAsync(); }
        return Back($"/Finance?period={t?.Date.Year}-{t?.Date.Month:00}&tx=true#islemler");
    }

    public async Task<IActionResult> OnPostApproveAsync(int id, DateOnly? renewal, int remind)
    {
        await Finance.ApproveSuggestion(id, renewal, remind <= 0 ? 3 : remind);
        return Back("/Finance#uyelikler", "Üyelik onaylandı ve hatırlatma ayarlandı.");
    }

    public async Task<IActionResult> OnPostRejectAsync(int id)
    {
        var s = await Db.Subscriptions.FirstOrDefaultAsync(x => x.Id == id && x.Status == SubscriptionStatus.Suggested);
        if (s is not null) { s.Status = SubscriptionStatus.Cancelled; await Db.SaveChangesAsync(); }
        return Back("/Finance#uyelikler", "Öneri reddedildi.");
    }

    public async Task<IActionResult> OnPostSubSaveAsync(int? id, string name, decimal amount, string currency, DateOnly? renewal, int remind, string status)
    {
        if (string.IsNullOrWhiteSpace(name) || amount < 0) return Back("/Finance#uyelikler", "Ad ve geçerli tutar gerekli.", "err");
        var st = Enum.TryParse<SubscriptionStatus>(status, out var parsed) ? parsed : SubscriptionStatus.Active;
        var s = id is null ? Db.Subscriptions.Add(new Subscription { ProviderKey = FinanceCalc.ProviderKey(name) }).Entity : await Db.Subscriptions.FirstOrDefaultAsync(x => x.Id == id);
        if (s is null) return Back("/Finance#uyelikler", "Üyelik bulunamadı.", "err");
        s.Name = name.Trim(); s.Amount = amount; s.Currency = currency; s.RenewalDate = renewal; s.RemindDaysBefore = remind; s.Status = st;
        await Db.SaveChangesAsync();
        await Reminders.SyncSubscription(s);
        return Back("/Finance#uyelikler", "Üyelik kaydedildi.");
    }

    public async Task<IActionResult> OnPostSubStatusAsync(int id, string status)
    {
        if (Enum.TryParse<SubscriptionStatus>(status, out var st)) await Finance.SetStatus(id, st);
        return Back("/Finance#uyelikler", "Üyelik durumu güncellendi.");
    }

    public async Task<IActionResult> OnPostBudgetAsync(string category, decimal limit)
    {
        var b = await Db.Budgets.FirstOrDefaultAsync(x => x.Category == category);
        if (limit <= 0) { if (b is not null) Db.Budgets.Remove(b); }
        else if (b is null) Db.Budgets.Add(new Budget { Category = category, MonthlyLimit = limit });
        else b.MonthlyLimit = limit;
        await Db.SaveChangesAsync();
        return Back("/Finance#butce", "Bütçe kaydedildi.");
    }
}
