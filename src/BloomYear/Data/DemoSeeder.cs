using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace BloomYear.Data;

/// <summary>
/// Development only (Demo:Enabled). Creates two sample accounts once: "demo" with a full history flagged as sample data, and "guest", empty,
/// to compare what two accounts can see. Dates are relative to the day of creation.
/// </summary>
public class DemoSeeder(IServiceScopeFactory scopes)
{
    public const string Password = "Bloom!Demo2026", DemoEmail = "demo@bloomyear.local", GuestEmail = "guest@bloomyear.local";

    public async Task RunAsync()
    {
        await CreateAsync(GuestEmail, "Sam", false);
        if (await CreateAsync(DemoEmail, "Lina", true) is { } demo)
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<CurrentUser>().Impersonate(demo);
            await FillAsync(scope.ServiceProvider.GetRequiredService<BloomDbContext>(), scope.ServiceProvider.GetRequiredService<CurrentUser>());
        }
    }

    private async Task<ApplicationUser?> CreateAsync(string email, string name, bool demo)
    {
        await using var scope = scopes.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        if (await users.FindByEmailAsync(email) != null) return null;
        var u = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, DisplayName = name, IsDemo = demo, TimeZoneId = TimeZones.Canonical(TimeZoneInfo.Local.Id), CreatedAt = DateTime.UtcNow };
        var result = await users.CreateAsync(u, Password);
        if (!result.Succeeded) throw new InvalidOperationException("Demo account: " + string.Join(" ", result.Errors.Select(e => e.Description)));
        await scope.ServiceProvider.GetRequiredService<AccountDataService>().InitialiseAsync(u);
        return u;
    }

    private static async Task FillAsync(BloomDbContext db, CurrentUser user)
    {
        var today = user.Today;
        var monday = today.Monday();
        var rnd = new Random(7);
        YearPlan Plan(int y) => db.YearPlans.Local.FirstOrDefault(p => p.Year == y) ?? db.YearPlans.Add(new() { Year = y, Theme = "Fewer things, done well", Vision = "Finish my studies calmly, move more, and keep three months of expenses aside." }).Entity;
        Goal Goal(string title, LifeCategory c, Priority p, int from, int to, string result, decimal hours, GoalStatus s = GoalStatus.Active)
        {
            var g = new Goal { Title = title, Category = c, Priority = p, StartDate = today.AddDays(from), TargetDate = today.AddDays(to), ExpectedResult = result, WeeklyHours = hours, Status = s };
            g.YearPlan = Plan(g.TargetDate.Year);
            if (s == GoalStatus.Completed) g.CompletedOn = today.AddDays(-9);
            return db.Goals.Add(g).Entity;
        }
        void Task(string title, Goal? g, GoalMilestone? m, Priority p, int minutes, int due, bool done, LifeCategory c = LifeCategory.Other, TaskState state = TaskState.ToDo)
        {
            var on = today.AddDays(Math.Min(0, due - rnd.Next(0, 2)));
            var t = new TaskItem { Title = title, Goal = g, Milestone = m, Priority = p, EstimatedMinutes = minutes, DueDate = today.AddDays(due), Category = g?.Category ?? c, Status = done ? TaskState.Completed : state };
            if (done) { t.CompletedOn = on; t.CompletedAt = on.Midnight().AddHours(17); t.ActualMinutes = minutes + rnd.Next(-1, 3) * 10; }
            db.Tasks.Add(t);
            if (done) db.TaskHistory.Add(new() { TaskItem = t, TaskTitle = title, Action = TaskAction.Completed, OccurredOn = on });
            if (state == TaskState.Postponed) db.TaskHistory.Add(new() { TaskItem = t, TaskTitle = title, Action = TaskAction.Rescheduled, OldDueDate = today.AddDays(due - 5), NewDueDate = t.DueDate, OccurredOn = today });
        }

        var thesis = Goal("Finish my master's thesis", LifeCategory.Education, Priority.High, -120, 60, "Submit 80 pages accepted by my supervisor", 8);
        var run = Goal("Run 10 km without stopping", LifeCategory.Health, Priority.Medium, -60, 45, "10 km in under 65 minutes", 3);
        var fund = Goal("Build an emergency fund", LifeCategory.Finance, Priority.Medium, -150, 150, "3,000 set aside", 0.5m);
        fund.ProgressMode = ProgressMode.Measured; fund.TargetValue = 3000; fund.CurrentValue = 1850; fund.Unit = "EUR";
        var spanish = Goal("Reach conversational Spanish", LifeCategory.Education, Priority.Low, -20, 200, "Hold a 15-minute conversation", 2, GoalStatus.Paused);
        var site = Goal("Publish my portfolio", LifeCategory.Career, Priority.High, -90, -7, "Site online with four projects", 3, GoalStatus.Completed);

        GoalMilestone M(Goal g, string title, int due, int order) => db.Milestones.Add(new() { Goal = g, Title = title, DueDate = today.AddDays(due), SortOrder = order }).Entity;
        var m1 = M(thesis, "Literature review", -55, 1); var m2 = M(thesis, "Experiments and results", -5, 2); var m3 = M(thesis, "Writing", 40, 3); M(thesis, "Defence rehearsal", 55, 4);
        var r1 = M(run, "Run 5 km", -20, 1); var r2 = M(run, "Run 8 km", 20, 2);
        M(spanish, "First 300 words", 30, 1);

        Task("Collect 30 references", thesis, m1, Priority.High, 180, -100, true); Task("Summarise the main articles", thesis, m1, Priority.High, 240, -80, true); Task("Write the state of the art", thesis, m1, Priority.High, 300, -57, true);
        Task("Prepare the test dataset", thesis, m2, Priority.High, 180, -40, true); Task("Run the experiments", thesis, m2, Priority.High, 240, -24, true); Task("Draw the result figures", thesis, m2, Priority.Medium, 120, -8, true);
        Task("Write the method chapter", thesis, m3, Priority.High, 240, 2, false, state: TaskState.InProgress); Task("Write the results chapter", thesis, m3, Priority.High, 300, 5, false); Task("Correct the introduction", thesis, m3, Priority.Medium, 90, 12, false);
        Task("Run 3 km twice", run, r1, Priority.Medium, 60, -45, true); Task("Run 5 km", run, r1, Priority.Medium, 40, -21, true); Task("Interval session", run, r2, Priority.Medium, 45, 0, false); Task("Run 6 km", run, r2, Priority.Medium, 50, 3, false);
        Task("Choose four projects", site, null, Priority.High, 60, -60, true); Task("Write the project pages", site, null, Priority.High, 180, -30, true); Task("Put the site online", site, null, Priority.High, 60, -9, true);
        Task("Reply to my supervisor", thesis, null, Priority.Urgent, 20, 0, false); Task("Pay the electricity bill", null, null, Priority.High, 10, 1, false, LifeCategory.Finance);
        Task("Book the dentist", null, null, Priority.Medium, 10, -2, false, LifeCategory.Health); Task("Sort the photos", null, null, Priority.Low, 120, 4, false, LifeCategory.Hobbies);
        Task("Tidy the storage room", null, null, Priority.Low, 150, 6, false, LifeCategory.Other, TaskState.Postponed); Task("Buy a birthday present", null, null, Priority.Medium, 45, 0, true, LifeCategory.Relationships);
        string[] small = ["Weekly groceries", "Clean the kitchen", "Call my parents", "Prepare lunches", "Reply to emails", "Laundry", "Review lecture notes", "Update the budget"];
        for (var i = 0; i < 46; i++) Task(small[i % small.Length], null, null, i % 5 == 0 ? Priority.High : Priority.Medium, 20 + 10 * rnd.Next(0, 5), -2 - i * 3, i > 1, i % 8 == 7 ? LifeCategory.Finance : LifeCategory.Other);

        foreach (var d in new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }) db.Availability.Add(new() { Day = d, Start = new(18, 0), End = new(20, 0) });
        db.Availability.Add(new() { Day = DayOfWeek.Saturday, Start = new(10, 0), End = new(12, 0) });

        void Event(string title, int day, int hour, int minutes, bool important = false, string? place = null, int? before = null)
        {
            var e = new CalendarEvent { Title = title, Start = today.AddDays(day).Midnight().AddHours(hour), IsImportant = important, Location = place, ReminderMinutesBefore = before };
            e.End = e.Start.AddMinutes(minutes);
            if (before is { } b) e.Reminders.Add(new() { Title = title, RemindAt = e.Start.AddMinutes(-b), IsDelivered = e.Start < user.Now });
            db.Events.Add(e);
        }
        Event("Meeting with my supervisor", 2, 14, 60, true, "Room B204", 1440); Event("Dinner with friends", 4, 19, 150); Event("Dentist", 9, 9, 45, true, "12 Garden Street", 1440); Event("Library workshop", -3, 10, 120);

        Habit H(string name, HabitFrequency f, int times, int mask, int from, LifeCategory c) => db.Habits.Add(new() { Name = name, Frequency = f, TimesPerWeek = times, DaysMask = mask, StartDate = today.AddDays(-from), Category = c }).Entity;
        var read = H("Read 20 minutes", HabitFrequency.Daily, 1, 0, 90, LifeCategory.PersonalDevelopment);
        var sport = H("Exercise", HabitFrequency.Weekly, 3, 0, 90, LifeCategory.Health);
        var write = H("Morning pages", HabitFrequency.Custom, 1, 0b0101010, 60, LifeCategory.PersonalDevelopment);
        foreach (var (h, share) in new[] { (read, 82), (sport, 45), (write, 75) })
            foreach (var d in h.StartDate.To(today.AddDays(-1)))
                if (HabitStats.IsPlanned(h, d) && rnd.Next(100) < share) h.Entries.Add(new() { Date = d });

        var cats = await db.ExpenseCategories.ToDictionaryAsync(c => c.Name);
        for (var i = 5; i >= 0; i--)
        {
            var m = today.MonthStart().AddMonths(-i);
            void Spend(string cat, string label, decimal amount, int day) { if (m.AddDays(day - 1) <= today) db.Expenses.Add(new() { ExpenseCategory = cats[cat], Label = label, Amount = amount, Date = m.AddDays(day - 1) }); }
            db.Incomes.Add(new() { Source = "Part-time job", Amount = 1150, Date = m });
            if (i % 2 == 0) db.Incomes.Add(new() { Source = "Tutoring", Amount = 120 + 20 * rnd.Next(0, 4), Date = m });
            Spend("Housing", "Rent", 480, 2); Spend("Transport", "Monthly pass", 38, 3); Spend("Health", "Pharmacy", 12 + rnd.Next(0, 15), 14);
            foreach (var day in new[] { 5, 12, 19, 26 }) Spend("Groceries", "Supermarket", 42 + rnd.Next(0, 25), day);
            Spend("Leisure", "Cinema and outings", 35 + rnd.Next(0, 50), 16); Spend("Education", "Books", 18 + rnd.Next(0, 30), 9);
            foreach (var (name, amount) in new[] { ("Housing", 500m), ("Groceries", 230m), ("Transport", 50m), ("Leisure", 70m) }) db.Budgets.Add(new() { ExpenseCategory = cats[name], Year = m.Year, Month = m.Month, Amount = amount });
        }
        var trip = db.SavingsGoals.Add(new() { Name = "Summer trip", TargetAmount = 900, TargetDate = today.AddMonths(6) }).Entity;
        for (var i = 4; i >= 1; i--) trip.Contributions.Add(new() { Amount = 80, Date = today.AddMonths(-i) });

        for (var i = 1; i <= 3; i++)
            db.WeeklyReviews.Add(new() { WeekStart = monday.AddDays(-7 * i), TasksCompleted = 5 - i, TasksPostponed = i % 2, GoalsProgress = 58 - 4 * i, Achievements = i == 1 ? "The result figures are finished." : "Kept the thesis moving.", Difficulties = "Evenings were shorter than planned.", NextPriorities = i == 1 ? "Method chapter first, everything else after." : "Protect two evenings for writing." });
        var last = today.MonthStart().AddMonths(-1);
        db.MonthlyReviews.Add(new() { Year = last.Year, Month = last.Month, Achievements = "Experiments finished on time.", LessonsLearned = "Two-hour sessions work better than whole Saturdays.", UnfinishedObjectives = "Spanish did not start.", NextPriorities = "Write the method and results chapters." });
        foreach (var x in new[] { (today.Month, "Write"), (today.AddMonths(1).Month, "Submit the draft") }) Plan(today.Year).Months.Add(new() { Month = x.Item1, Focus = x.Item2 });
        await db.SaveChangesAsync();
    }
}
