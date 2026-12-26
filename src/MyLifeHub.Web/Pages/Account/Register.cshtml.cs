using System.Net.Mail;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using MyLifeHub.Web.Data;

namespace MyLifeHub.Web.Pages.Account;

public class RegisterModel : PageModel
{
    private readonly AppDb _db;
    public RegisterModel(AppDb db) => _db = db;

    [BindProperty] public string DisplayName { get; set; } = "";
    [BindProperty] public string Email { get; set; } = "";
    [BindProperty] public string Password { get; set; } = "";
    public string? Error { get; set; }

    public void OnGet() { }

    public async Task<IActionResult> OnPostAsync()
    {
        var email = (Email ?? "").Trim().ToLowerInvariant();
        var name = (DisplayName ?? "").Trim();
        if (name.Length < 2) { Error = "Ad soyad gerekli."; return Page(); }
        if (!MailAddress.TryCreate(email, out _)) { Error = "Geçerli bir e-posta girin."; return Page(); }
        if ((Password ?? "").Length < 8) { Error = "Parola en az 8 karakter olmalı."; return Page(); }
        if (await _db.Users.AnyAsync(u => u.Email == email)) { Error = "Bu e-posta ile zaten bir hesap var."; return Page(); }

        var user = new AppUser { Email = email, DisplayName = name };
        user.PasswordHash = new PasswordHasher<AppUser>().HashPassword(user, Password!);
        _db.Users.Add(user);
        await _db.SaveChangesAsync();
        await LoginModel.SignIn(HttpContext, user);
        return LocalRedirect("/");
    }
}
