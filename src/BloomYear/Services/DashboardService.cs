using BloomYear.Data;
using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace BloomYear.Services;

public class DashboardService(BloomDbContext db, CurrentUser user, GoalService goals, HabitService habits, AnalyticsService analytics)
{
    public async Task<DashboardVm> BuildAsync(DateOnly? date)
    {
        var today = user.Today;
        var day = date ?? today;
        var monday = day.Monday();
        var soon = day.AddDays(7);
        DateTime from = day == today ? user.Now : day.Midnight(), until = soon.AddDays(1).Midnight();

        var tasks = await db.Tasks.AsNoTracking().Include(t => t.Goal).Where(t => t.DueDate == day || t.CompletedOn == day)
            .OrderBy(t => t.Status == TaskState.Completed).ThenByDescending(t => t.Priority).ThenBy(t => t.Id).ToListAsync();
        var overdue = day != today ? [] : await db.Tasks.AsNoTracking().Include(t => t.Goal).Where(t => t.DueDate < today && t.Status != TaskState.Completed).OrderBy(t => t.DueDate).ToListAsync();
        DateTime dayStart = day.Midnight(), dayEnd = day.AddDays(1).Midnight();
        var blocks = await db.Blocks.AsNoTracking().Include(b => b.TaskItem).Where(b => b.Start >= dayStart && b.Start < dayEnd).OrderBy(b => b.Start).ToListAsync();

        var upcoming = (await db.Tasks.Where(t => t.DueDate > day && t.DueDate <= soon && t.Status != TaskState.Completed).OrderBy(t => t.DueDate).Take(8).ToListAsync())
            .Select(t => new AgendaItem(t.DueDate!.Value.Midnight(), true, t.Title, "Task", $"/Tasks/Details/{t.Id}"))
            .Concat((await db.Goals.Where(g => g.TargetDate >= day && g.TargetDate <= day.AddDays(30) && g.Status == GoalStatus.Active).ToListAsync())
                .Select(g => new AgendaItem(g.TargetDate.Midnight(), true, g.Title, "Goal", $"/Goals/Details/{g.Id}"))).OrderBy(a => a.When).Take(8).ToList();
        var agenda = (await db.Events.Where(e => e.End > from && e.Start < until).OrderBy(e => e.Start).Take(8).ToListAsync())
            .Select(e => new AgendaItem(e.Start, e.IsAllDay, e.Title, e.IsImportant ? "Important event" : "Event", $"/Calendar?date={e.Start:yyyy-MM-dd}"))
            .Concat((await db.Reminders.Where(r => r.CalendarEventId == null && !r.IsDelivered && r.RemindAt >= from && r.RemindAt < until).ToListAsync())
                .Select(r => new AgendaItem(r.RemindAt, false, r.Title, "Reminder", $"/Calendar?date={r.RemindAt:yyyy-MM-dd}"))).OrderBy(a => a.When).Take(6).ToList();

        var active = (await goals.WithSteps().AsNoTracking().Where(g => g.Status == GoalStatus.Active).OrderBy(g => g.TargetDate).ToListAsync()).Select(goals.Card).ToList();

        DateOnly lastMonday = monday.AddDays(-7), sunday = monday.AddDays(6);
        var done = await db.Tasks.Where(t => t.CompletedOn >= lastMonday && t.CompletedOn <= sunday)
            .Select(t => new { On = t.CompletedOn!.Value, Minutes = t.ActualMinutes ?? t.EstimatedMinutes }).ToListAsync();
        var week = monday.To(sunday).ToList();
        var petals = await analytics.PetalsAsync(day.Year);

        var ticks = (await habits.AllAsync()).Where(h => HabitStats.IsPlanned(h, day) || h.Entries.Any(e => e.Date == day)).Select(h =>
        {
            var n = h.Entries.Count(e => e.Date >= monday && e.Date <= sunday);
            return new HabitTick(h.Id, h.Name, h.Entries.Any(e => e.Date == day), $"{n} of {HabitStats.WeekGoal(h)} this week");
        }).ToList();

        var month = today.AddDays(-30);
        var achievements = (await db.Goals.Where(g => g.CompletedOn >= month).OrderByDescending(g => g.CompletedOn).Take(3).Select(g => new { g.Title, g.CompletedOn }).ToListAsync())
            .Select(g => $"Goal reached: {g.Title} ({Fmt.Day(g.CompletedOn!.Value)})")
            .Concat((await db.Tasks.Where(t => t.CompletedOn >= month && t.Priority >= Priority.High).OrderByDescending(t => t.CompletedAt).Take(4).Select(t => new { t.Title, t.CompletedOn }).ToListAsync())
                .Select(t => $"{t.Title} ({Fmt.Day(t.CompletedOn!.Value)})")).Take(5).ToList();

        string? reviewDue = null;
        if (day == today && today.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday && !await db.WeeklyReviews.AnyAsync(r => r.WeekStart == monday)) reviewDue = "week";

        return new(user.DisplayName, day, user.Now, tasks.Select(TaskRow.From).ToList(), overdue.Select(TaskRow.From).ToList(), blocks.Select(BlockRow.From).ToList(), upcoming, agenda,
            active, active.Count == 0 ? 0 : (int)Math.Round(active.Average(g => g.Progress)), done.Count(d => d.On >= monday), done.Where(d => d.On >= monday).Sum(d => d.Minutes),
            done.Count(d => d.On < monday), petals[day.Month - 1].Done, petals[day.Month - 1].Total, ticks, petals, achievements,
            new("Tasks completed this week", "bar", week.Select(d => d.ToString("ddd")).ToList(), [new("Completed", week.Select(d => (decimal)done.Count(x => x.On == d)).ToList())], "", 170),
            !await db.Tasks.AnyAsync() && !await db.Goals.AnyAsync(), await db.Availability.AnyAsync(), reviewDue);
    }
}
