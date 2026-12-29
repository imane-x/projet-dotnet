using System.Net;
using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Models.ViewModels;
using BloomYear.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BloomYear.Tests;

public class AccountTests(App app) : IClassFixture<App>
{
    [Fact] public async Task Register_confirm_and_sign_in() => Assert.Contains("Ada", await (await app.SignUp("Ada")).Text("/Dashboard"));

    [Fact] public async Task Unconfirmed_address_cannot_sign_in()
    {
        var c = new Browser(app, "wait@example.test");
        await c.Post("/Account/Register", new() { ["DisplayName"] = "Wait", ["Email"] = c.Email, ["Password"] = App.Password, ["Confirm"] = App.Password });
        var r = await c.Post("/Account/Login", new() { ["Email"] = c.Email, ["Password"] = App.Password });
        Assert.Contains("Confirm your email address first", await r.Content.ReadAsStringAsync());
    }
    [Fact] public async Task Weak_password_is_refused()
    {
        var r = await new Browser(app, "x").Post("/Account/Register", new() { ["DisplayName"] = "Weak", ["Email"] = "weak@example.test", ["Password"] = "aaaaaaaaaaaa", ["Confirm"] = "aaaaaaaaaaaa" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.DoesNotContain(app.Mail.Sent, m => m.To == "weak@example.test");
    }
    [Fact] public async Task Registration_does_not_reveal_existing_accounts()
    {
        var known = await app.SignUp();
        var r = await new Browser(app, "x").Post("/Account/Register", new() { ["DisplayName"] = "Again", ["Email"] = known.Email, ["Password"] = App.Password, ["Confirm"] = App.Password });
        Assert.Equal("/Account/CheckInbox", r.Headers.Location?.ToString());
        Assert.Contains("already have", app.Mail.Sent.Last(m => m.To == known.Email).Subject);
    }
    [Fact] public async Task Forgotten_password_can_be_reset_once()
    {
        var c = await app.SignUp();
        await c.Post("/Account/Logout");
        await c.Post("/Account/ForgotPassword", new() { ["Email"] = c.Email });
        var q = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(app.Mail.LastLink(c.Email)).Query);
        Dictionary<string, string> form = new() { ["UserId"] = q["userId"]!, ["Token"] = q["token"]!, ["Password"] = "Another-Pass-99", ["Confirm"] = "Another-Pass-99" };
        Assert.Equal("/Account/Login", await c.Ok("/Account/ResetPassword", form));
        await c.SignIn("Another-Pass-99");
        await c.Post("/Account/Logout");
        Assert.Equal(HttpStatusCode.OK, (await c.Post("/Account/ResetPassword", form)).StatusCode); // the link is used up
    }
    [Fact] public async Task Repeated_failures_lock_the_account()
    {
        var c = await app.SignUp();
        await c.Post("/Account/Logout");
        for (var i = 0; i < 5; i++) await c.Post("/Account/Login", new() { ["Email"] = c.Email, ["Password"] = "wrong" });
        Assert.Contains("Too many attempts", await (await c.Post("/Account/Login", new() { ["Email"] = c.Email, ["Password"] = App.Password })).Content.ReadAsStringAsync());
    }
    [Fact] public async Task Profile_and_password_can_be_changed()
    {
        var c = await app.SignUp();
        await c.Ok("/Settings/Profile", new() { ["Profile.DisplayName"] = "Renamed", ["Profile.TimeZoneId"] = "UTC", ["Profile.Currency"] = "GBP" });
        Assert.Contains("Renamed", await c.Text("/Dashboard"));
        await c.Ok("/Settings/Password", new() { ["CurrentPassword"] = App.Password, ["NewPassword"] = "Changed-Pass-1", ["Confirm"] = "Changed-Pass-1" });
        await c.Post("/Account/Logout");
        await c.SignIn("Changed-Pass-1");
    }
    [Fact] public async Task Deleting_the_account_erases_everything()
    {
        var c = await Everything.Create(app);
        Assert.Contains("not your current password", await (await c.Browser.Post("/Settings/Delete", new() { ["password"] = "wrong" })).Content.ReadAsStringAsync());
        var id = await app.As(c.Browser.Email, (db, sp) => Task.FromResult(sp.GetRequiredService<CurrentUser>().RequiredId));
        await c.Browser.Ok("/Settings/Delete", new() { ["password"] = App.Password });
        await using var scope = app.Services.CreateAsyncScope();
        var ctx = scope.ServiceProvider.GetRequiredService<Data.BloomDbContext>();
        Assert.False(await ctx.Users.AnyAsync(u => u.Id == id));
        foreach (var (name, rows) in await Everything.Snapshot(ctx, id)) Assert.True(rows.Count == 0, name);
    }
    [Fact] public async Task External_return_url_is_ignored()
    {
        var c = await app.SignUp();
        await c.Post("/Account/Logout");
        var r = await c.Post("/Account/Login", new() { ["Email"] = c.Email, ["Password"] = App.Password, ["ReturnUrl"] = "https://evil.example/" });
        Assert.Equal("/Dashboard", r.Headers.Location?.ToString());
    }
}

/// <summary>One account with at least one record of every kind.</summary>
public record Everything(Browser Browser, int Goal, int Milestone, int Task)
{
    public static async Task<Everything> Create(App app)
    {
        var c = await app.SignUp("Owner");
        var goal = await c.Goal("Private goal");
        await c.Ok($"/Goals/AddMilestone/{goal}", new() { ["Title"] = "Private milestone" });
        var milestone = await app.As(c.Email, db => db.Milestones.Select(m => m.Id).FirstAsync());
        await c.Task("Private late task", "2027-03-09");
        var task = await c.Task("Private task", goal: goal, milestone: milestone);
        await c.Availability();
        await c.Ok("/Planner/Suggest", new() { ["week"] = "2027-03-10" });
        await c.Ok("/Planner/AddBlock", new() { ["TaskId"] = $"{task}", ["Date"] = "2027-03-12", ["Start"] = "18:00", ["Minutes"] = "30" });
        await c.Post("/Calendar/Save", new() { ["Title"] = "Private event", ["Start"] = "2027-03-11T09:00", ["End"] = "2027-03-11T10:00", ["ReminderMinutesBefore"] = "15" });
        await c.Post("/Calendar/Reminder", new() { ["Title"] = "Private reminder", ["RemindAt"] = "2027-03-11T09:00" });
        await c.Ok("/Habits/Create", new() { ["Name"] = "Private habit", ["Frequency"] = "Daily", ["TimesPerWeek"] = "1", ["Category"] = "Health", ["StartDate"] = "2027-03-01" });
        var habit = await app.As(c.Email, db => db.Habits.Select(h => h.Id).FirstAsync());
        await c.Ok($"/Habits/Toggle/{habit}?date=2027-03-09");
        await c.Ok($"/Habits/Pause/{habit}", new() { ["paused"] = "true" });
        var category = await app.As(c.Email, db => db.ExpenseCategories.Select(h => h.Id).FirstAsync());
        await c.Ok("/Finance/Income", new() { ["Source"] = "Private income", ["Amount"] = "1000.50", ["Date"] = "2027-03-01" });
        await c.Ok("/Finance/Expense", new() { ["Label"] = "Private expense", ["ExpenseCategoryId"] = $"{category}", ["Amount"] = "250.25", ["Date"] = "2027-03-02" });
        await c.Ok($"/Finance/Budget/{category}", new() { ["month"] = "2027-03-01", ["amount"] = "300" });
        await c.Ok("/Finance/Savings", new() { ["Name"] = "Private savings", ["TargetAmount"] = "500" });
        await c.Ok($"/Finance/Contribute/{await app.As(c.Email, db => db.SavingsGoals.Select(h => h.Id).FirstAsync())}", new() { ["amount"] = "100", ["withdraw"] = "false" });
        await c.Ok("/Reviews/Weekly", new() { ["week"] = "2027-03-10", ["Form.Achievements"] = "Private words" });
        await c.Ok("/Reviews/Monthly", new() { ["month"] = "2027-03-10", ["Form.Notes"] = "Private words" });
        await c.Ok("/Year", new() { ["Year"] = "2027", ["Form.Theme"] = "Private theme", ["Form.Months[0].Month"] = "3", ["Form.Months[0].Focus"] = "Private focus" });
        await c.Ok("/Assistant/Send", new() { ["text"] = "I want to learn Java, beginner, 5 hours a week, in 3 months" });
        await app.As(c.Email, async (_, sp) => await sp.GetRequiredService<NotificationService>().GenerateAsync());
        return new(c, goal, milestone, task);
    }

    /// <summary>All personal rows of an account as text, table by table, read without the ownership filter.</summary>
    public static async Task<Dictionary<string, List<string>>> Snapshot(Data.BloomDbContext db, string userId)
    {
        var result = new Dictionary<string, List<string>>();
        foreach (var type in db.Model.GetEntityTypes().Where(t => typeof(IOwned).IsAssignableFrom(t.ClrType)))
            result[type.ClrType.Name] = await (Task<List<string>>)typeof(Everything).GetMethod(nameof(Rows), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.MakeGenericMethod(type.ClrType).Invoke(null, [db, userId])!;
        return result;
    }
    private static async Task<List<string>> Rows<T>(Data.BloomDbContext db, string userId) where T : OwnedEntity
    {
        var rows = await db.Set<T>().IgnoreQueryFilters().AsNoTracking().Where(x => x.UserId == userId).OrderBy(x => x.Id).ToListAsync();
        return rows.Select(r => string.Join("|", db.Model.FindEntityType(typeof(T))!.GetProperties().Select(p => p.PropertyInfo!.GetValue(r)))).ToList();
    }
}

public class SecurityTests(App app) : IClassFixture<App>
{
    private static IEnumerable<(string Url, bool Post)> Actions() =>
        from t in typeof(Program).Assembly.GetTypes() where t.IsSubclassOf(typeof(Controllers.BloomController)) && t != typeof(Controllers.AccountController)
        from m in t.GetMethods() where m.DeclaringType == t && !m.IsSpecialName && (typeof(Task).IsAssignableFrom(m.ReturnType) || typeof(Microsoft.AspNetCore.Mvc.IActionResult).IsAssignableFrom(m.ReturnType))
        select ($"/{t.Name.Replace("Controller", "")}/{m.Name}", m.IsDefined(typeof(Microsoft.AspNetCore.Mvc.HttpPostAttribute), false));

    [Fact] public async Task Every_private_page_requires_sign_in()
    {
        var anonymous = new Browser(app, "nobody");
        Assert.True(Actions().Count() > 80);
        foreach (var (url, post) in Actions())
        {
            var r = post ? await anonymous.Post(url) : await anonymous.Http.GetAsync(url);
            Assert.True(r.StatusCode == HttpStatusCode.Redirect && r.Headers.Location!.ToString().Contains("/Account/Login"), $"{url} {r.StatusCode}");
        }
    }
    [Fact] public async Task Every_post_requires_an_antiforgery_token()
    {
        var c = await app.SignUp();
        foreach (var (url, _) in Actions().Where(a => a.Post)) Assert.True(HttpStatusCode.BadRequest == (await c.Post(url, token: false)).StatusCode, url);
    }

    /// <summary>A second account tries every action with the identifiers of the first one, in the address and in the form.</summary>
    [Fact] public async Task Changing_identifiers_never_reaches_another_account()
    {
        var owner = await Everything.Create(app);
        var intruder = await app.SignUp("Intruder");
        var ownerId = await app.As(owner.Browser.Email, (_, sp) => Task.FromResult(sp.GetRequiredService<CurrentUser>().RequiredId));
        async Task<Dictionary<string, List<string>>> Look() { await using var s = app.Services.CreateAsyncScope(); return await Everything.Snapshot(s.ServiceProvider.GetRequiredService<Data.BloomDbContext>(), ownerId); }
        var before = await Look();
        Assert.All(before, t => Assert.True(t.Value.Count > 0, $"no {t.Key} to attack"));
        var ids = before.Values.SelectMany(r => r).Select(r => int.Parse(r.Split('|')[0])).Distinct().Where(i => i <= 200).ToList();

        Dictionary<string, string> form = new()
        {
            ["UserId"] = ownerId, ["Title"] = "Stolen", ["Name"] = "Stolen", ["Label"] = "Stolen", ["Source"] = "Stolen", ["StartDate"] = "2027-03-01", ["TargetDate"] = "2027-04-01", ["TargetAmount"] = "5", ["amount"] = "5", ["value"] = "5",
            ["status"] = "Completed", ["date"] = "2027-03-10", ["DueDate"] = "2027-03-20", ["Start"] = "2027-03-10T12:00", ["End"] = "2027-03-10T13:00", ["RemindAt"] = "2027-03-20T10:00", ["week"] = "2027-03-10", ["month"] = "2027-03-10",
            ["newDate"] = "2027-03-20", ["accept"] = "true", ["paused"] = "false", ["read"] = "true", ["withTasks"] = "true", ["Minutes"] = "30", ["EstimatedMinutes"] = "30", ["Frequency"] = "Daily", ["TimesPerWeek"] = "1", ["kind"] = "event",
            ["Proposal.Title"] = "Stolen", ["Proposal.StartDate"] = "2027-03-10", ["Proposal.TargetDate"] = "2027-04-10", ["Proposal.Milestones[0].Title"] = "Stolen", ["Proposal.Milestones[0].DueDate"] = "2027-04-10"
        };
        // Settings/Delete would remove the intruder; actions without an identifier only touch the caller.
        var targets = Actions().Where(a => !a.Url.StartsWith("/Settings")).ToList();
        foreach (var id in ids)
            await Parallel.ForEachAsync(targets, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (a, _) =>
            {
                if (a.Post) await intruder.Post($"{a.Url}/{id}", new(form) { ["TaskId"] = $"{id}", ["GoalId"] = $"{id}", ["MilestoneId"] = $"{id}", ["ExpenseCategoryId"] = $"{id}" });
                else if (await (await intruder.Http.GetAsync($"{a.Url}/{id}")).Content.ReadAsStringAsync() is var html) Assert.DoesNotContain("Private ", html);
            });
        foreach (var (table, rows) in await Look()) Assert.Equal(before[table], rows);
        foreach (var url in new[] { $"/Goals/Details/{owner.Goal}", $"/Goals/Edit/{owner.Goal}", $"/Tasks/Details/{owner.Task}", $"/Tasks/Edit/{owner.Task}" }) Assert.Equal(HttpStatusCode.NotFound, (await intruder.Http.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await intruder.Post($"/Tasks/Delete/{owner.Task}")).StatusCode);
        // Linking an own task to somebody else's goal is refused too.
        var linked = await intruder.Post("/Tasks/Create", new() { ["Title"] = "Mine", ["EstimatedMinutes"] = "30", ["GoalId"] = $"{owner.Goal}" });
        Assert.Contains("Choose one of your goals", await linked.Content.ReadAsStringAsync());
        Assert.DoesNotContain("Private", await intruder.Text("/Calendar/Feed?from=2027-01-01&to=2027-12-31&kinds=event,task,block,goal,reminder"));
    }

    [Fact] public async Task The_database_context_refuses_to_write_for_another_account()
    {
        var (a, b) = (await app.SignUp(), await app.SignUp());
        var other = await app.As(b.Email, (_, sp) => Task.FromResult(sp.GetRequiredService<CurrentUser>().RequiredId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => app.As(a.Email, db => { db.Tasks.Add(new() { Title = "x", UserId = other }); return db.SaveChangesAsync(); }));
    }
    [Fact] public async Task Text_is_encoded()
    {
        var c = await app.SignUp();
        await c.Task("<script>alert(1)</script>");
        Assert.DoesNotContain("<script>alert(1)", await c.Http.GetStringAsync("/Tasks"));
    }
}
