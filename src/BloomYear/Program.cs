using System.Globalization;
using System.Threading.RateLimiting;
using BloomYear.Data;
using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

// The interface is in English and HTML number and date inputs always post invariant values,
// so the culture must not depend on the regional settings of the server.
var culture = CultureInfo.GetCultureInfo("en-GB");
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = culture;
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

var builder = WebApplication.CreateBuilder(args);
var dev = builder.Environment.IsDevelopment();
var config = builder.Configuration;

builder.Services.AddDbContext<BloomDbContext>(o => o.UseSqlServer(config.GetConnectionString("BloomYear")));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<CurrentUser>();

builder.Services.AddIdentity<ApplicationUser, IdentityRole>(o =>
    {
        o.SignIn.RequireConfirmedEmail = true;
        o.User.RequireUniqueEmail = true;
        o.Password.RequiredLength = 10;
        o.Password.RequireNonAlphanumeric = false;
        o.Lockout.MaxFailedAccessAttempts = 5;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(10);
    })
    .AddEntityFrameworkStores<BloomDbContext>().AddDefaultTokenProviders().AddClaimsPrincipalFactory<BloomClaimsFactory>();
builder.Services.ConfigureApplicationCookie(o =>
{
    o.LoginPath = "/Account/Login";
    o.AccessDeniedPath = "/Account/Login";
    o.Cookie.Name = "BloomYear.Auth";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.Cookie.SecurePolicy = dev ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    o.ExpireTimeSpan = TimeSpan.FromDays(14);
    o.SlidingExpiration = true;
    // Background requests get a status code instead of the login page.
    o.Events.OnRedirectToLogin = c =>
    {
        if (c.Request.Headers.Accept.ToString().Contains("application/json")) c.Response.StatusCode = 401; else c.Response.Redirect(c.RedirectUri);
        return Task.CompletedTask;
    };
});
builder.Services.AddAntiforgery(o => { o.HeaderName = "X-CSRF-TOKEN"; o.Cookie.Name = "BloomYear.Csrf"; o.Cookie.SecurePolicy = dev ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always; });
// Private by default: a page is public only when it says so with [AllowAnonymous].
builder.Services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
builder.Services.AddControllersWithViews(o => { o.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()); o.Filters.Add<RuleExceptionFilter>(); });
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("auth", c => HttpMethods.IsPost(c.Request.Method)
        ? RateLimitPartition.GetFixedWindowLimiter(c.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new() { PermitLimit = config.GetValue("RateLimit:AuthPerMinute", 20), Window = TimeSpan.FromMinutes(1) })
        : RateLimitPartition.GetNoLimiter(""));
});

builder.Services.AddSingleton<SchedulingService>();
builder.Services.AddScoped<GoalService>().AddScoped<TaskService>().AddScoped<PlanningService>().AddScoped<CalendarService>().AddScoped<HabitService>()
    .AddScoped<FinanceService>().AddScoped<AnalyticsService>().AddScoped<DashboardService>().AddScoped<ReviewService>().AddScoped<YearPlanService>()
    .AddScoped<NotificationService>().AddScoped<AssistantService>().AddScoped<ReportService>().AddScoped<AccountDataService>();
builder.Services.AddSingleton<DemoSeeder>().AddSingleton<NotificationWorker>();
if (config.GetValue("Notifications:Enabled", true)) builder.Services.AddHostedService(s => s.GetRequiredService<NotificationWorker>());

var smtp = config.GetSection("Smtp").Get<SmtpOptions>() ?? new();
if (!string.IsNullOrWhiteSpace(smtp.Host)) builder.Services.AddSingleton<IMailer>(new SmtpMailer(smtp));
else if (dev) builder.Services.AddSingleton<DevMailer>().AddSingleton<IMailer>(s => s.GetRequiredService<DevMailer>());
else throw new InvalidOperationException("Smtp:Host is not configured. Accounts are confirmed by email, so BloomYear cannot run outside Development without a mail server.");

var app = builder.Build();

if (config.GetValue<bool>("Database:MigrateOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<BloomDbContext>().Database.MigrateAsync();
}
if (dev && config.GetValue<bool>("Demo:Enabled")) await app.Services.GetRequiredService<DemoSeeder>().RunAsync();

if (!dev) { app.UseExceptionHandler("/Home/Error"); app.UseHsts(); app.UseHttpsRedirection(); }
app.UseStatusCodePagesWithReExecute("/Home/Status/{0}");
app.UseRequestLocalization(o =>
{
    o.DefaultRequestCulture = new(culture);
    o.SupportedCultures = o.SupportedUICultures = [culture];
    o.RequestCultureProviders.Clear();
});
app.Use(async (c, next) =>
{
    var h = c.Response.Headers;
    h.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data:; font-src 'self' data:; style-src 'self' 'unsafe-inline'; script-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
    h.XContentTypeOptions = "nosniff";
    h["Referrer-Policy"] = "same-origin";
    // Personal pages must not stay in a cache. Set last, and only when nothing else decided (static files, antiforgery).
    c.Response.OnStarting(() => { if (h.CacheControl.Count == 0) h.CacheControl = "no-store"; return Task.CompletedTask; });
    await next();
});
app.UseRouting();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.MapStaticAssets().AllowAnonymous();
app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id:int?}").WithStaticAssets();
app.Run();

public partial class Program;
