using System.Text;
using System.Text.Encodings.Web;
using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Models.ViewModels;
using BloomYear.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;

namespace BloomYear.Controllers;

[AllowAnonymous, EnableRateLimiting("auth")]
public class AccountController(UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn, IMailer mail, AccountDataService data, ILogger<AccountController> log) : BloomController
{
    private bool SignedIn => User.Identity?.IsAuthenticated == true;

    [HttpGet] public IActionResult Register() => SignedIn ? RedirectToAction("Index", "Dashboard") : View(new RegisterForm());

    [HttpPost]
    public async Task<IActionResult> Register(RegisterForm f)
    {
        if (!ModelState.IsValid) return View(f);
        var email = f.Email.Trim();
        if (await users.FindByEmailAsync(email) is { } existing)
        {
            // The page must not reveal that an address is registered; its owner is told by email instead.
            if (!existing.EmailConfirmed) await SendConfirmationAsync(existing);
            else await TrySendAsync(email, "You already have a BloomYear account", $"<p>Somebody tried to register with this address, which already has an account.</p>{Button(Link(nameof(Login)), "Sign in")}<p>Forgot your password? You can reset it from the sign-in page.</p>");
            return RedirectToAction(nameof(CheckInbox));
        }
        var u = new ApplicationUser { UserName = email, Email = email, DisplayName = f.DisplayName.Trim(), TimeZoneId = TimeZones.Canonical(f.TimeZoneId), CreatedAt = DateTime.UtcNow };
        var result = await users.CreateAsync(u, f.Password);
        if (!result.Succeeded)
        {
            foreach (var e in result.Errors) ModelState.AddModelError(e.Code.StartsWith("Password") ? nameof(f.Password) : "", e.Description);
            return View(f);
        }
        await data.InitialiseAsync(u);
        await SendConfirmationAsync(u);
        return RedirectToAction(nameof(CheckInbox));
    }

    [HttpGet] public IActionResult CheckInbox() => View();

    [HttpGet]
    public async Task<IActionResult> ConfirmEmail(string? userId, string? token)
    {
        var ok = userId != null && Decode(token) is { } t && await users.FindByIdAsync(userId) is { } u && (u.EmailConfirmed || (await users.ConfirmEmailAsync(u, t)).Succeeded);
        return View(ok);
    }

    [HttpGet] public IActionResult ResendConfirmation() => View(new EmailForm());
    [HttpPost]
    public async Task<IActionResult> ResendConfirmation(EmailForm f)
    {
        if (!ModelState.IsValid) return View(f);
        if (await users.FindByEmailAsync(f.Email.Trim()) is { EmailConfirmed: false } u) await SendConfirmationAsync(u);
        return RedirectToAction(nameof(CheckInbox));
    }

    [HttpGet] public IActionResult Login(string? returnUrl) => SignedIn ? RedirectToAction("Index", "Dashboard") : View(new LoginForm { ReturnUrl = returnUrl });

    [HttpPost]
    public async Task<IActionResult> Login(LoginForm f)
    {
        if (!ModelState.IsValid) return View(f);
        var u = await users.FindByEmailAsync(f.Email.Trim());
        var result = u is null ? Microsoft.AspNetCore.Identity.SignInResult.Failed : await signIn.PasswordSignInAsync(u, f.Password, f.Remember, lockoutOnFailure: true);
        if (result.Succeeded) return Url.IsLocalUrl(f.ReturnUrl) ? LocalRedirect(f.ReturnUrl) : RedirectToAction("Index", "Dashboard");
        if (result.IsLockedOut) ModelState.AddModelError("", "Too many attempts. Wait 10 minutes, or reset your password.");
        // Only somebody who knows the password learns that the address is not confirmed.
        else if (result.IsNotAllowed && u != null && await users.CheckPasswordAsync(u, f.Password)) { ViewBag.Unconfirmed = true; ModelState.AddModelError("", "Confirm your email address first, using the link we sent you."); }
        else ModelState.AddModelError("", "The email address or the password is not correct.");
        return View(f);
    }

    [HttpPost]
    public async Task<IActionResult> Logout() { await signIn.SignOutAsync(); return RedirectToAction("Index", "Home"); }

    [HttpGet] public IActionResult ForgotPassword() => View(new EmailForm());
    [HttpPost]
    public async Task<IActionResult> ForgotPassword(EmailForm f)
    {
        if (!ModelState.IsValid) return View(f);
        if (await users.FindByEmailAsync(f.Email.Trim()) is { EmailConfirmed: true } u)
        {
            var token = Encode(await users.GeneratePasswordResetTokenAsync(u));
            await TrySendAsync(u.Email!, "Reset your BloomYear password", $"<p>Hello {HtmlEncoder.Default.Encode(u.DisplayName)},</p><p>Use this link within one day to choose a new password.</p>{Button(Link(nameof(ResetPassword), new { userId = u.Id, token }), "Choose a new password")}<p>If you did not ask for this, ignore this message.</p>");
        }
        return RedirectToAction(nameof(CheckInbox));
    }

    [HttpGet]
    public IActionResult ResetPassword(string? userId, string? token) => userId is null || token is null ? RedirectToAction(nameof(ForgotPassword)) : View(new ResetForm { UserId = userId, Token = token });
    [HttpPost]
    public async Task<IActionResult> ResetPassword(ResetForm f)
    {
        if (!ModelState.IsValid) return View(f);
        var u = await users.FindByIdAsync(f.UserId);
        if (u is null || Decode(f.Token) is not { } token) { ModelState.AddModelError("", "This link is not valid. Ask for a new one."); return View(f); }
        var result = await users.ResetPasswordAsync(u, token, f.Password);
        if (!result.Succeeded)
        {
            foreach (var e in result.Errors) ModelState.AddModelError("", e.Code == "InvalidToken" ? "This link has expired or was already used. Ask for a new one." : e.Description);
            return View(f);
        }
        await users.SetLockoutEndDateAsync(u, null);
        Success("Password changed. You can sign in.");
        return RedirectToAction(nameof(Login));
    }

    private async Task SendConfirmationAsync(ApplicationUser u)
    {
        var token = Encode(await users.GenerateEmailConfirmationTokenAsync(u));
        await TrySendAsync(u.Email!, "Confirm your BloomYear account", $"<p>Hello {HtmlEncoder.Default.Encode(u.DisplayName)},</p><p>Confirm your address to start using BloomYear.</p>{Button(Link(nameof(ConfirmEmail), new { userId = u.Id, token }), "Confirm my address")}");
    }
    private async Task TrySendAsync(string to, string subject, string html)
    {
        try { await mail.SendAsync(to, subject, html); }
        catch (Exception ex) { log.LogError(ex, "An account email could not be sent"); }
    }
    private string Link(string action, object? values = null) => Url.Action(action, "Account", values, Request.Scheme)!;
    private static string Button(string url, string text) => $"<p><a href=\"{HtmlEncoder.Default.Encode(url)}\">{text}</a></p>";
    private static string Encode(string token) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
    private static string? Decode(string? token) { try { return token is null ? null : Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(token)); } catch (FormatException) { return null; } }
}

/// <summary>Shows the messages that were not really sent. Exists only in Development without a mail server.</summary>
[AllowAnonymous]
public class DevMailController(IServiceProvider services, IWebHostEnvironment env) : Controller
{
    public IActionResult Index() => env.IsDevelopment() && services.GetService<DevMailer>() is { } m ? View(m.Latest()) : NotFound();
}
