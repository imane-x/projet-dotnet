using System.Net;
using System.Text.RegularExpressions;
using BloomYear.Data;
using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BloomYear.Tests;

public class TestClock : TimeProvider
{
    /// <summary>A Wednesday, 10:00 UTC.</summary>
    public DateTimeOffset Now { get; set; } = new(2027, 3, 10, 10, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}
public class TestMailer : IMailer
{
    public List<(string To, string Subject, string Html)> Sent { get; } = [];
    public Task SendAsync(string to, string subject, string html, CancellationToken ct = default) { lock (Sent) Sent.Add((to, subject, html)); return Task.CompletedTask; }
    public string LastLink(string to) { lock (Sent) return WebUtility.HtmlDecode(Regex.Match(Sent.Last(m => m.To == to).Html, "href=\"([^\"]+)\"").Groups[1].Value); }
}

/// <summary>The real application on a real, temporary LocalDB database, deleted afterwards. Only the clock and the mail server are replaced.</summary>
public class App : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly bool _owner;
    public string Database { get; }
    public TestClock Clock { get; } = new();
    public TestMailer Mail { get; } = new();
    public App() : this(null) { }
    /// <summary>With an existing database: the same data after a restart.</summary>
    internal App(string? existing) { _owner = existing is null; Database = existing ?? $"BloomYear_Test_{Guid.NewGuid():N}"; }

    protected override void ConfigureWebHost(IWebHostBuilder b)
    {
        b.UseEnvironment("Development");
        b.UseSetting("ConnectionStrings:BloomYear", $"Server=(localdb)\\MSSQLLocalDB;Database={Database};Trusted_Connection=True;TrustServerCertificate=True");
        b.UseSetting("Demo:Enabled", "false");
        b.UseSetting("Notifications:Enabled", "false");
        b.UseSetting("RateLimit:AuthPerMinute", "100000");
        b.UseSetting("Logging:LogLevel:Default", "Warning");
        b.ConfigureTestServices(s => { s.AddSingleton<TimeProvider>(Clock); s.AddSingleton<IMailer>(Mail); });
    }
    public Task InitializeAsync() { _ = Services; return Task.CompletedTask; }
    async Task IAsyncLifetime.DisposeAsync()
    {
        if (_owner) { await using var scope = Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<BloomDbContext>().Database.EnsureDeletedAsync(); }
        await DisposeAsync();
    }

    public async Task<T> As<T>(string email, Func<BloomDbContext, IServiceProvider, Task<T>> f)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BloomDbContext>();
        scope.ServiceProvider.GetRequiredService<CurrentUser>().Impersonate(await db.Users.FirstAsync(u => u.Email == email));
        return await f(db, scope.ServiceProvider);
    }
    public Task<T> As<T>(string email, Func<BloomDbContext, Task<T>> f) => As(email, (db, _) => f(db));

    public const string Password = "Secret-Pass-2027";
    /// <summary>Goes through the real registration, confirmation and sign-in pages.</summary>
    public async Task<Browser> SignUp(string name = "Test")
    {
        var email = $"{name.ToLower()}-{Guid.NewGuid():N}@example.test";
        var c = new Browser(this, email);
        await c.Post("/Account/Register", new() { ["DisplayName"] = name, ["Email"] = email, ["Password"] = Password, ["Confirm"] = Password, ["TimeZoneId"] = "UTC" });
        Assert.Contains("Address confirmed", await c.Text(new Uri(Mail.LastLink(email)).PathAndQuery));
        await c.SignIn();
        return c;
    }
}

public class Browser(App app, string email)
{
    public string Email => email;
    public HttpClient Http { get; } = app.CreateClient(new() { BaseAddress = new("http://localhost"), AllowAutoRedirect = false });
    private string? _token;

    public async Task SignIn(string password = App.Password) { var r = await Post("/Account/Login", new() { ["Email"] = email, ["Password"] = password }); Assert.Equal("/Dashboard", r.Headers.Location?.ToString()); _token = null; }
    public async Task<string> Text(string url) { var r = await Http.GetAsync(url); Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {url}"); return WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync()); }
    public async Task<HttpResponseMessage> Post(string url, Dictionary<string, string>? data = null, bool token = true, string? accept = null)
    {
        data = new(data ?? []);
        if (token) data["__RequestVerificationToken"] = _token ??= await Token();
        var m = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(data) };
        if (accept != null) m.Headers.Accept.ParseAdd(accept);
        var r = await Http.SendAsync(m);
        if (url.StartsWith("/Account")) _token = null;
        return r;
    }
    /// <summary>Posts and requires the redirect that follows a success.</summary>
    public async Task<string> Ok(string url, Dictionary<string, string>? data = null)
    {
        var r = await Post(url, data);
        Assert.True(r.StatusCode == HttpStatusCode.Redirect, $"{(int)r.StatusCode} {url}: {Regex.Match(await r.Content.ReadAsStringAsync(), "(?s)(field-validation-error|validation-summary-errors).{0,300}").Value}");
        return r.Headers.Location!.ToString();
    }
    private async Task<string> Token()
    {
        var html = await Http.GetStringAsync("/Account/ForgotPassword");
        return Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
    }

    public async Task<int> Goal(string title = "Learn Java", string target = "2027-06-30") =>
        int.Parse((await Ok("/Goals/Create", new() { ["Title"] = title, ["StartDate"] = "2027-03-01", ["TargetDate"] = target, ["WeeklyHours"] = "2.5", ["Category"] = "Education", ["Priority"] = "Medium", ["ProgressMode"] = "Steps" })).Split('/')[^1]);
    public async Task<int> Task(string title, string due = "2027-03-10", int minutes = 60, string priority = "Medium", int? goal = null, int? milestone = null)
    {
        await Ok("/Tasks/Create", new() { ["Title"] = title, ["DueDate"] = due, ["EstimatedMinutes"] = $"{minutes}", ["Priority"] = priority, ["Status"] = "ToDo", ["Category"] = "Other", ["GoalId"] = $"{goal}", ["MilestoneId"] = $"{milestone}" });
        return await app.As(email, db => db.Tasks.Where(t => t.Title == title).MaxAsync(t => t.Id));
    }
    /// <summary>Two hours every evening from Monday to Friday.</summary>
    public Task Availability() => Ok("/Planner/Availability", Enumerable.Range(1, 5).SelectMany(i => new[] { ($"Rows[{i - 1}].Day", ((DayOfWeek)i).ToString()), ($"Rows[{i - 1}].Start", "18:00"), ($"Rows[{i - 1}].End", "20:00") }).ToDictionary(x => x.Item1, x => x.Item2));
}
