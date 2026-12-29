using System.Net;
using System.Text.Json;
using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Models.ViewModels;
using BloomYear.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UglyToad.PdfPig;

namespace BloomYear.Tests;

public class ProductivityTests(App app) : IClassFixture<App>
{
    [Fact] public async Task Goal_with_milestones_progresses_when_tasks_are_completed()
    {
        var c = await app.SignUp();
        var g = await c.Goal();
        foreach (var m in new[] { "First", "Second" }) await c.Ok($"/Goals/AddMilestone/{g}", new() { ["Title"] = m });
        var first = await app.As(c.Email, db => db.Milestones.Where(m => m.Title == "First").Select(m => m.Id).SingleAsync());
        var t = await c.Task("Step one", goal: g, milestone: first);
        Task<GoalDetailsVm?> Read() => app.As(c.Email, (_, sp) => sp.GetRequiredService<GoalService>().DetailsAsync(g));
        Assert.Equal((2, 0), ((await Read())!.Milestones.Count, (await Read())!.Card.Progress));
        await c.Ok($"/Tasks/Status/{t}", new() { ["status"] = "Completed" });
        Assert.Equal(50, (await Read())!.Card.Progress);
        await c.Ok($"/Tasks/Status/{t}", new() { ["status"] = "ToDo" });
        Assert.Equal(0, (await Read())!.Card.Progress);
        Assert.Contains("Step one", await c.Text($"/Goals/Details/{g}"));
    }
    [Fact] public async Task Goal_lifecycle_follows_its_rules()
    {
        var c = await app.SignUp(); var g = await c.Goal();
        Task<GoalStatus> Status() => app.As(c.Email, db => db.Goals.Where(x => x.Id == g).Select(x => x.Status).SingleAsync());
        foreach (var s in new[] { GoalStatus.Paused, GoalStatus.Active, GoalStatus.Completed, GoalStatus.Archived }) { await c.Ok($"/Goals/Status/{g}", new() { ["status"] = $"{s}" }); Assert.Equal(s, await Status()); }
        await c.Ok($"/Goals/Status/{g}", new() { ["status"] = "Paused" }); // not allowed from the archive: message, no change
        Assert.Equal(GoalStatus.Archived, await Status());
        await c.Task("Keep me", goal: g);
        await c.Ok($"/Goals/Delete/{g}", new() { ["withTasks"] = "false" });
        Assert.True(await app.As(c.Email, db => db.Tasks.AnyAsync(t => t.Title == "Keep me" && t.GoalId == null)));
    }
    [Fact] public async Task Invalid_goal_is_explained()
    {
        var c = await app.SignUp();
        var r = await c.Post("/Goals/Create", new() { ["Title"] = "x", ["StartDate"] = "2027-03-10", ["TargetDate"] = "2027-01-01" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.False(await app.As(c.Email, db => db.Goals.AnyAsync()));
    }
    [Fact] public async Task Tasks_can_be_filtered_searched_sorted_and_keep_their_history()
    {
        var c = await app.SignUp();
        await c.Task("Alpha", "2027-03-09", priority: "Low"); var b = await c.Task("Beta", "2027-03-10", priority: "Urgent"); await c.Task("Gamma", "2027-03-20");
        async Task Expect(string query, params string[] titles) { var html = await c.Text("/Tasks?" + query); foreach (var t in new[] { "Alpha", "Beta", "Gamma" }) Assert.True(html.Contains($">{t}</a>") == titles.Contains(t), $"{query} {t}"); }
        await Expect("", "Alpha", "Beta", "Gamma"); await Expect("view=today", "Beta"); await Expect("view=overdue", "Alpha"); await Expect("view=week", "Beta"); await Expect("priority=Low", "Alpha"); await Expect("q=amm", "Gamma"); await Expect("date=2027-03-20", "Gamma"); await Expect("status=Completed");
        var sorted = await c.Text("/Tasks?sort=Priority"); Assert.True(sorted.IndexOf(">Beta<") < sorted.IndexOf(">Alpha<"));
        await c.Ok($"/Tasks/Reschedule/{b}", new() { ["date"] = "2027-03-15" });
        await c.Ok($"/Tasks/Status/{b}", new() { ["status"] = "Completed" });
        var actions = await app.As(c.Email, db => db.TaskHistory.Where(h => h.TaskItemId == b).OrderBy(h => h.Id).Select(h => h.Action).ToListAsync());
        Assert.Equal([TaskAction.Created, TaskAction.Rescheduled, TaskAction.Completed], actions);
        await c.Ok($"/Tasks/Delete/{b}");
        Assert.Contains("(deleted)", await c.Text("/Tasks/History"));
    }
    [Fact] public async Task Planner_proposes_and_only_acceptance_changes_the_schedule()
    {
        var c = await app.SignUp(); await c.Availability();
        await c.Task("Report", "2027-03-12", 180, "High");
        Task<int> Blocks() => app.As(c.Email, db => db.Blocks.CountAsync());
        await c.Ok("/Planner/Suggest", new() { ["week"] = "2027-03-08" });
        var ids = await app.As(c.Email, db => db.Suggestions.OrderBy(s => s.Start).Select(s => s.Id).ToListAsync());
        Assert.Equal((2, 0), (ids.Count, await Blocks()));
        await c.Ok($"/Planner/Accept/{ids[0]}"); await c.Ok($"/Planner/Reject/{ids[1]}");
        var block = await app.As(c.Email, db => db.Blocks.SingleAsync());
        Assert.Equal((new DateTime(2027, 3, 10, 18, 0, 0), 120), (block.Start, block.Minutes));
        // A second task in the same slot is refused.
        var other = await c.Task("Other");
        await c.Ok("/Planner/AddBlock", new() { ["TaskId"] = $"{other}", ["Date"] = "2027-03-10", ["Start"] = "19:00", ["Minutes"] = "30" });
        Assert.Equal(1, await Blocks());
        Assert.Contains("overlaps with \"Report\"", await c.Text("/Planner"));
    }
    [Fact] public async Task Reality_check_detects_overload_and_respects_the_decision()
    {
        var c = await app.SignUp(); await c.Availability(); // 6 hours are left this week
        var low = await c.Task("Low one", "2027-03-12", 180, "Low"); var low2 = await c.Task("Low two", "2027-03-12", 120, "Low"); await c.Task("High one", "2027-03-12", 300, "High");
        Task<RealityCheckVm> Check() => app.As(c.Email, (_, sp) => sp.GetRequiredService<PlanningService>().RealityCheckAsync(new(2027, 3, 10)));
        var r = await Check();
        Assert.Equal((600, 360), (r.DemandMinutes, r.AvailableMinutes));
        Assert.Contains("requires 10 h, but you only have 6 h available", r.Verdict);
        Assert.All(r.Moves, m => Assert.Equal(Priority.Low, m.Priority));
        Task<DateOnly?> Due(int id) => app.As(c.Email, db => db.Tasks.Where(t => t.Id == id).Select(t => t.DueDate).SingleAsync());
        await c.Ok("/Planner/DecideMove", new() { ["taskId"] = $"{low}", ["week"] = "2027-03-08", ["newDate"] = "2027-03-16", ["accept"] = "false" });
        Assert.Equal(new DateOnly(2027, 3, 12), await Due(low));
        Assert.DoesNotContain((await Check()).Moves, m => m.TaskId == low);
        await c.Ok("/Planner/DecideMove", new() { ["taskId"] = $"{low2}", ["week"] = "2027-03-08", ["newDate"] = "2027-03-16", ["accept"] = "true" });
        Assert.Equal(new DateOnly(2027, 3, 16), await Due(low2));
        Assert.Equal(480, (await Check()).DemandMinutes);
    }
    [Fact] public async Task Calendar_events_survive_a_restart_and_can_be_moved()
    {
        var c = await app.SignUp();
        var r = await c.Post("/Calendar/Save", new() { ["Title"] = "Defence", ["Start"] = "2027-03-11T09:00", ["End"] = "2027-03-11T10:00", ["ReminderMinutesBefore"] = "60" });
        var id = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetInt32();
        await c.Post($"/Calendar/Move/{id}", new() { ["kind"] = "event", ["Start"] = "2027-03-12T14:00:00", ["End"] = "2027-03-12T15:00:00", ["AllDay"] = "false" });
        await using var restarted = new App(app.Database);
        var again = new Browser(restarted, c.Email); await again.SignIn();
        var feed = await again.Text("/Calendar/Feed?from=2027-03-01&to=2027-04-01&kinds=event");
        Assert.Contains("Defence", feed); Assert.Contains("2027-03-12T14:00:00", feed);
        Assert.Equal(new DateTime(2027, 3, 12, 13, 0, 0), await restarted.As(c.Email, db => db.Reminders.Select(x => x.RemindAt).SingleAsync()));
        Assert.Equal(HttpStatusCode.BadRequest, (await c.Post("/Calendar/Save", new() { ["Title"] = "Bad", ["Start"] = "2027-03-11T09:00", ["End"] = "2027-03-11T08:00" }, accept: "application/json")).StatusCode);
        await c.Post($"/Calendar/Delete/{id}");
        Assert.Equal("[]", await c.Text("/Calendar/Feed?from=2027-03-01&to=2027-04-01&kinds=event"));
    }
}

public class PersonalTests(App app) : IClassFixture<App>
{
    [Fact] public async Task Habit_check_in_pause_and_statistics()
    {
        var c = await app.SignUp();
        await c.Ok("/Habits/Create", new() { ["Name"] = "Read", ["Frequency"] = "Daily", ["TimesPerWeek"] = "1", ["Category"] = "Hobbies", ["StartDate"] = "2027-03-08" });
        var id = await app.As(c.Email, db => db.Habits.Select(h => h.Id).SingleAsync());
        await c.Ok($"/Habits/Toggle/{id}?date=2027-03-08"); await c.Ok($"/Habits/Toggle/{id}?date=2027-03-10");
        await c.Ok($"/Habits/Toggle/{id}?date=2027-03-11"); // the future is refused
        Task<HabitDetailsVm?> Read() => app.As(c.Email, (_, sp) => sp.GetRequiredService<HabitService>().DetailsAsync(id, null));
        var d = (await Read())!;
        Assert.Equal((2, 3, 2), (d.MonthDone, d.MonthExpected, d.TotalCheckIns));
        await c.Ok($"/Habits/Toggle/{id}?date=2027-03-10");
        Assert.Equal(1, (await Read())!.TotalCheckIns);
        await c.Ok($"/Habits/Pause/{id}", new() { ["paused"] = "true" }); Assert.True((await Read())!.Row.IsPaused);
        await c.Ok($"/Habits/Pause/{id}", new() { ["paused"] = "false" }); Assert.False((await Read())!.Row.IsPaused);
    }
    [Fact] public async Task Finance_entries_update_the_summaries()
    {
        var c = await app.SignUp();
        var cat = await app.As(c.Email, db => db.ExpenseCategories.Where(x => x.Name == "Groceries").Select(x => x.Id).SingleAsync());
        await c.Ok("/Finance/Income", new() { ["Source"] = "Salary", ["Amount"] = "1500.50", ["Date"] = "2027-03-01" });
        await c.Ok("/Finance/Expense", new() { ["Label"] = "Market", ["ExpenseCategoryId"] = $"{cat}", ["Amount"] = "120.25", ["Date"] = "2027-03-05" });
        await c.Ok("/Finance/Expense", new() { ["Label"] = "Last month", ["ExpenseCategoryId"] = $"{cat}", ["Amount"] = "99", ["Date"] = "2027-02-05" });
        await c.Ok($"/Finance/Budget/{cat}", new() { ["month"] = "2027-03-01", ["amount"] = "200" });
        var f = await app.As(c.Email, (_, sp) => sp.GetRequiredService<FinanceService>().MonthAsync(new(2027, 3, 10)));
        Assert.Equal((1500.50m, 120.25m, 1380.25m, 79.75m), (f.Income, f.Expenses, f.Balance, f.RemainingBudget));
        await c.Ok($"/Finance/DeleteCategory/{cat}"); // refused: it is in use
        Assert.Contains("still has 2 expenses", await c.Text("/Finance"));
        await c.Ok("/Finance/Savings", new() { ["Name"] = "Trip", ["TargetAmount"] = "400", ["TargetDate"] = "2027-07-01" });
        var s = await app.As(c.Email, db => db.SavingsGoals.Select(x => x.Id).SingleAsync());
        await c.Ok($"/Finance/Contribute/{s}", new() { ["amount"] = "100", ["withdraw"] = "false" }); await c.Ok($"/Finance/Contribute/{s}", new() { ["amount"] = "500", ["withdraw"] = "true" });
        Assert.Equal((25, 75m), (await app.As(c.Email, (_, sp) => sp.GetRequiredService<FinanceService>().SavingsAsync())).Select(x => (x.Percent, x.PerMonth!.Value)).Single());
    }
    [Fact] public async Task Reviews_are_saved_edited_and_retrieved()
    {
        var c = await app.SignUp();
        await c.Ok("/Reviews/Weekly", new() { ["week"] = "2027-03-10", ["Form.Achievements"] = "First words" }); await c.Ok("/Reviews/Weekly", new() { ["week"] = "2027-03-08", ["Form.Achievements"] = "Better words" });
        await c.Ok("/Reviews/Monthly", new() { ["month"] = "2027-03-10", ["Form.LessonsLearned"] = "Sleep more" });
        Assert.Equal(1, await app.As(c.Email, db => db.WeeklyReviews.CountAsync()));
        Assert.Contains("Better words", await c.Text("/Reviews/Weekly?week=2027-03-12")); Assert.Contains("Sleep more", await c.Text("/Reviews/Monthly?month=2027-03-01"));
    }
    [Fact] public async Task Year_plan_is_saved()
    {
        var c = await app.SignUp();
        await c.Ok("/Year", new() { ["Year"] = "2027", ["Form.Theme"] = "Calm", ["Form.Months[0].Month"] = "4", ["Form.Months[0].Focus"] = "Exams" });
        var html = await c.Text("/Year?year=2027"); Assert.Contains("Calm", html); Assert.Contains("Exams", html);
    }
    [Fact] public async Task Pdf_reports_contain_the_real_records()
    {
        var c = await Everything.Create(app);
        await c.Browser.Ok($"/Tasks/Status/{c.Task}", new() { ["status"] = "Completed" });
        async Task<string> Pdf(string url) { var r = await c.Browser.Http.GetAsync(url); Assert.Equal("application/pdf", r.Content.Headers.ContentType?.MediaType); using var d = PdfDocument.Open(await r.Content.ReadAsByteArrayAsync()); return string.Join(" ", d.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text)); }
        var month = await Pdf("/Analytics/MonthlyReport?month=2027-03-01");
        foreach (var s in new[] { "March 2027", "Private task", "Private goal", "€1,000.50", "€250.25", "Private words" }) Assert.Contains(s, month);
        Assert.DoesNotContain("sample data", month);
        Assert.Contains("Private theme", await Pdf("/Analytics/AnnualReport?year=2027")); Assert.Contains("Private milestone", await Pdf("/Analytics/GoalReport"));
    }
    [Fact] public async Task Analytics_follow_the_date_range()
    {
        var c = await app.SignUp(); var t = await c.Task("Done", "2027-03-09"); await c.Task("Open", "2027-03-08"); await c.Task("Future", "2027-03-30");
        await c.Ok($"/Tasks/Status/{t}", new() { ["status"] = "Completed" });
        Task<AnalyticsVm> Range(string a, string b) => app.As(c.Email, (_, sp) => sp.GetRequiredService<AnalyticsService>().RangeAsync(DateOnly.Parse(a), DateOnly.Parse(b)));
        var m = await Range("2027-03-01", "2027-03-31"); Assert.Equal((1, 2, 1), (m.DueDone, m.DueTotal, m.CompletedTasks));
        Assert.Equal(0, (await Range("2027-01-01", "2027-01-31")).CompletedTasks);
    }
}

public class AssistantAndNotificationTests(App app) : IClassFixture<App>
{
    private Task<List<Notification>> Generate(Browser c) => app.As(c.Email, (_, sp) => sp.GetRequiredService<NotificationService>().GenerateAsync());
    private Task<AssistantVm> Chat(Browser c) => app.As(c.Email, (_, sp) => sp.GetRequiredService<AssistantService>().ConversationAsync());
    private async Task<ChatRow> Say(Browser c, string text) { await c.Ok("/Assistant/Send", new() { ["text"] = text }); return (await Chat(c)).Messages[^1]; }

    [Fact] public async Task Guided_conversation_leads_to_an_edited_plan()
    {
        var c = await app.SignUp();
        Assert.Contains("current level in Java", (await Say(c, "I want to learn Java, but I don't have a plan.")).Text);
        Assert.Contains("How much time", (await Say(c, "Beginner")).Text);
        Assert.Contains("did not understand", (await Say(c, "whenever")).Text);
        Assert.Contains("When do you want", (await Say(c, "5 hours a week")).Text);
        var plan = await Say(c, "in 3 months");
        Assert.Equal(4, plan.Proposal!.Milestones.Count);
        Assert.Equal(0, await app.As(c.Email, db => db.Goals.CountAsync())); // nothing before acceptance
        var url = await c.Ok($"/Assistant/Accept/{plan.Id}", new()
        {
            ["Proposal.Title"] = "Learn Java well", ["Proposal.StartDate"] = "2027-03-10", ["Proposal.TargetDate"] = "2027-06-10", ["Proposal.WeeklyHours"] = "5", ["Proposal.Category"] = "Education",
            ["Proposal.Milestones[0].Include"] = "true", ["Proposal.Milestones[0].Title"] = "Basics", ["Proposal.Milestones[0].DueDate"] = "2027-04-10",
            ["Proposal.Milestones[0].Tasks[0].Include"] = "true", ["Proposal.Milestones[0].Tasks[0].Title"] = "Install", ["Proposal.Milestones[0].Tasks[0].Minutes"] = "30", ["Proposal.Milestones[0].Tasks[0].DueDate"] = "2027-03-12",
            ["Proposal.Milestones[0].Tasks[1].Include"] = "false", ["Proposal.Milestones[0].Tasks[1].Title"] = "Dropped", ["Proposal.Milestones[0].Tasks[1].DueDate"] = "2027-03-12"
        });
        var page = await c.Text(url); Assert.Contains("Learn Java well", page); Assert.Contains("Install", page); Assert.DoesNotContain("Dropped", page);
    }
    [Fact] public async Task Vague_goals_are_questioned_and_plans_can_be_rejected()
    {
        var c = await app.SignUp();
        Assert.Contains("too broad", (await Say(c, "I want to be better")).Text);
        Assert.Contains("How much time", (await Say(c, "read 12 books")).Text);
        await Say(c, "2 hours a week"); var plan = await Say(c, "in 6 months");
        await c.Ok($"/Assistant/Reject/{plan.Id}");
        Assert.Equal(0, await app.As(c.Email, db => db.Goals.CountAsync()));
        Assert.Contains("fixed rules", (await Say(c, "What is the capital of Peru?")).Text);
    }
    [Fact] public async Task Existing_goal_is_broken_down()
    {
        var c = await app.SignUp(); var g = await c.Goal("Learn Spanish");
        var plan = await Say(c, "Break down Learn Spanish"); Assert.NotNull(plan.Proposal);
        await c.Ok($"/Assistant/Accept/{plan.Id}", new() { ["Proposal.GoalId"] = "999999", ["Proposal.Title"] = "Learn Spanish", ["Proposal.StartDate"] = "2027-03-10", ["Proposal.TargetDate"] = "2027-06-10", ["Proposal.Milestones[0].Include"] = "true", ["Proposal.Milestones[0].Title"] = "Words", ["Proposal.Milestones[0].DueDate"] = "2027-04-10" });
        Assert.Equal(g, await app.As(c.Email, db => db.Milestones.Select(m => m.GoalId).SingleAsync()));
    }
    [Fact] public async Task Assistant_answers_about_the_week()
    {
        var c = await app.SignUp(); await c.Availability(); await c.Task("Huge", "2027-03-12", 900);
        Assert.Contains("requires 15 h", (await Say(c, AssistantService.Overloaded)).Text);
        Assert.Contains("Your schedule has not changed", (await Say(c, AssistantService.PlanWeek)).Text);
        Assert.Contains("completed 0 tasks", (await Say(c, AssistantService.Summary)).Text);
        Assert.Equal(0, await app.As(c.Email, db => db.Blocks.CountAsync()));
    }
    [Fact] public async Task Notices_are_generated_once_for_each_cause()
    {
        var c = await app.SignUp();
        await c.Task("Late", "2027-03-08"); var due = await c.Task("Soon", "2027-03-11"); await c.Task("Far", "2027-04-20"); await c.Goal("Near goal", "2027-03-15");
        await c.Post("/Calendar/Save", new() { ["Title"] = "Meeting", ["Start"] = "2027-03-10T10:30", ["End"] = "2027-03-10T11:00", ["ReminderMinutesBefore"] = "60" });
        // Reminder time has passed while the event is still ahead: it is announced at once.
        var first = await Generate(c);
        Assert.Equal(["Late", "Meeting", "Near goal", "Soon"], first.Select(n => n.Title).Order());
        Assert.Empty(await Generate(c));
        var id = await app.As(c.Email, db => db.Notifications.Where(n => n.Title == "Late").Select(n => n.Id).SingleAsync());
        await c.Ok($"/Notifications/Delete/{id}"); Assert.Empty(await Generate(c)); Assert.DoesNotContain(">Late<", await c.Text("/Notifications"));
        await c.Ok("/Notifications/ReadAll"); Assert.Contains("\"unread\":0", await c.Text("/Notifications/Count"));
        await c.Ok($"/Tasks/Reschedule/{due}", new() { ["date"] = "2027-03-10" }); // a new deadline is a new cause
        Assert.Equal("Soon", Assert.Single(await Generate(c)).Title);
    }
    [Fact] public async Task Preferences_are_respected()
    {
        var c = await app.SignUp(); await c.Task("Late", "2027-03-08");
        Dictionary<string, string> p = new() { ["Preferences.TaskLeadDays"] = "1", ["Preferences.GoalLeadDays"] = "7", ["Preferences.DailyTime"] = "11:00", ["Preferences.ReviewTime"] = "09:00", ["Preferences.WeeklyReviewDay"] = "Wednesday", ["Preferences.TaskOverdue"] = "true", ["Preferences.WeeklyReview"] = "true" };
        await c.Ok("/Settings/Preferences", p);
        Assert.Equal(NotificationType.WeeklyReview, Assert.Single(await Generate(c)).Type); // 10:00: the daily check at 11:00 has not come yet
        p["Preferences.DailyTime"] = "09:00"; p["Preferences.TaskOverdue"] = "false"; await c.Ok("/Settings/Preferences", p); Assert.Empty(await Generate(c));
        p["Preferences.TaskOverdue"] = "true"; await c.Ok("/Settings/Preferences", p); Assert.Equal("Late", Assert.Single(await Generate(c)).Title);
    }
    [Fact] public async Task The_worker_serves_all_accounts_and_sends_email_on_request()
    {
        var (a, b) = (await app.SignUp(), await app.SignUp()); await a.Task("For A", "2027-03-08"); await b.Task("For B", "2027-03-08");
        await app.As(a.Email, async db => { (await db.NotificationPreferences.SingleAsync()).EmailEnabled = true; return await db.SaveChangesAsync(); });
        var worker = app.Services.GetRequiredService<NotificationWorker>();
        await Task.WhenAll(worker.RunOnceAsync(default), worker.RunOnceAsync(default)); // two runs at the same moment
        await worker.RunOnceAsync(default);
        foreach (var c in new[] { a, b }) Assert.Equal(1, await app.As(c.Email, db => db.Notifications.CountAsync(n => n.Type == NotificationType.TaskOverdue)));
        Assert.Contains("For A", Assert.Single(app.Mail.Sent, m => m.To == a.Email && m.Subject.Contains("notification")).Html);
        Assert.DoesNotContain(app.Mail.Sent, m => m.To == b.Email && m.Subject.Contains("notification"));
    }
}
