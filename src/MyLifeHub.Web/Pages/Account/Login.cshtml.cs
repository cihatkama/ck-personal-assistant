using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using MyLifeHub.Web.Data;

namespace MyLifeHub.Web.Pages.Account;

public class LoginModel : PageModel
{
    private readonly AppDb _db;
    private readonly IMemoryCache _cache;
    public LoginModel(AppDb db, IMemoryCache cache) { _db = db; _cache = cache; }

    [BindProperty] public string Email { get; set; } = "";
    [BindProperty] public string Password { get; set; } = "";
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }
    public string? Error { get; set; }

    public void OnGet() { }

    public static async Task SignIn(HttpContext ctx, AppUser u)
    {
        var id = new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, u.Id.ToString()), new Claim(ClaimTypes.Name, u.DisplayName), new Claim(ClaimTypes.Email, u.Email),
        }, CookieAuthenticationDefaults.AuthenticationScheme);
        await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(id));
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var email = (Email ?? "").Trim().ToLowerInvariant();
        var key = "login:" + email;
        var fails = _cache.Get<int>(key);
        if (fails >= 5) { Error = "Çok fazla başarısız deneme. Lütfen 10 dakika sonra tekrar deneyin."; return Page(); }

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == email);
        var ok = user is not null &&
                 new PasswordHasher<AppUser>().VerifyHashedPassword(user, user.PasswordHash, Password ?? "") != PasswordVerificationResult.Failed;
        if (!ok)
        {
            _cache.Set(key, fails + 1, TimeSpan.FromMinutes(10));
            Error = "E-posta veya parola hatalı.";
            return Page();
        }
        _cache.Remove(key);
        await SignIn(HttpContext, user!);
        return LocalRedirect(Url.IsLocalUrl(ReturnUrl) ? ReturnUrl! : "/");
    }
}
