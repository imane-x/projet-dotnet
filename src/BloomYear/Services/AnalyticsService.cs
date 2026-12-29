using BloomYear.Data;
using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace BloomYear.Services;

/// <summary>
/// Every statistic shown in the application is computed here from the database.
/// Completion rate = tasks due in the period that are completed / tasks due in the period (for a range that reaches into the
/// future, only up to today). Productivity = tasks completed in the period, whatever their due date.
/// </summary>
public class AnalyticsService(BloomDbContext db, CurrentUser user, GoalService goals, HabitService habits, FinanceService finance)
{
    public async Task<List<Petal>> PetalsAsync(int year)
    {
        DateOnly from = new(year, 1, 1), to = new(year, 12, 31);
        var months = await db.Tasks.Where(t => t.DueDate >= from && t.DueDate <= to).GroupBy(t => t.DueDate!.Value.Month)
            .Select(g => new { Month = g.Key, Total = g.Count(), Done = g.Count(t => t.Status == TaskState.Completed) }).ToListAsync();
        return Enumerable.Range(1, 12).Select(m => months.FirstOrDefault(x => x.Month == m) is { } x ? new Petal(m, x.Done, x.Total) : new Petal(m, 0, 0)).ToList();
    }

    public async Task<PeriodFacts> FactsAsync(DateOnly from, DateOnly to)
    {
        var today = user.Today;
        var completed = await db.Tasks.AsNoTracking().Include(t => t.Goal).Where(t => t.CompletedOn >= from && t.CompletedOn <= to).OrderBy(t => t.CompletedOn).ToListAsync();
        var due = await db.Tasks.AsNoTracking().Include(t => t.Goal).Where(t => t.DueDate >= from && t.DueDate <= to).OrderBy(t => t.DueDate).ToListAsync();
        var postponed = await db.TaskHistory.Where(h => h.Action == TaskAction.Rescheduled && h.NewDueDate > h.OldDueDate && h.OccurredOn >= from && h.OccurredOn <= to)
            .Select(h => new { h.TaskItemId, h.TaskTitle }).Distinct().ToListAsync();
        var cards = (await goals.WithSteps().AsNoTracking().Where(g => g.StartDate <= to && (g.Status == GoalStatus.Active || g.Status == GoalStatus.Paused ||
            (g.CompletedOn >= from && g.CompletedOn <= to))).OrderBy(g => g.TargetDate).ToListAsync()).Select(g => (Card: goals.Card(g), g.CompletedOn)).ToList();
        return new(from, to, completed.Select(TaskRow.From).ToList(), postponed.DistinctBy(p => p.TaskItemId is { } id ? $"#{id}" : p.TaskTitle).Select(p => p.TaskTitle).ToList(),
            completed.Sum(t => t.ActualMinutes ?? t.EstimatedMinutes), due.Count(t => t.Status == TaskState.Completed), due.Count, cards.Select(c => c.Card).ToList(),
            cards.Where(c => c.CompletedOn != null).Select(c => c.Card.Title).ToList(),
            due.Where(t => t.Status != TaskState.Completed && t.DueDate < today).Select(TaskRow.From).ToList());
    }

    public async Task<AnalyticsVm> RangeAsync(DateOnly from, DateOnly to)
    {
        if (to < from) throw new RuleException("The end date must be on or after the start date.");
        if (to.DayNumber - from.DayNumber > 1100) throw new RuleException("Choose a range of three years or less.");
        var today = user.Today;
        var until = to < today ? to : today;
        var completed = await db.Tasks.Where(t => t.CompletedOn >= from && t.CompletedOn <= to)
            .Select(t => new { On = t.CompletedOn!.Value, Minutes = t.ActualMinutes ?? t.EstimatedMinutes }).ToListAsync();
        var due = await db.Tasks.Where(t => t.DueDate >= from && t.DueDate <= until).Select(t => new { On = t.DueDate!.Value, Done = t.Status == TaskState.Completed }).ToListAsync();
        var allGoals = await goals.WithSteps().AsNoTracking().Where(g => g.StartDate <= to && (g.CompletedOn == null || g.CompletedOn >= from) && g.Status != GoalStatus.Archived).ToListAsync();
        var weeks = new List<DateOnly>();
        for (var w = from.Monday(); w <= until; w = w.AddDays(7)) weeks.Add(w);
        var months = new List<DateOnly>();
        for (var m = from.MonthStart(); m <= until; m = m.AddMonths(1)) months.Add(m);
        var shown = allGoals.Where(g => g.Status is GoalStatus.Active or GoalStatus.Completed or GoalStatus.Paused).OrderByDescending(GoalProgress.Percent).Take(12).ToList();
        var habitRows = (await habits.AllAsync()).Select(h => (h.Name, Stat: HabitStats.Consistency(h, from, to, today))).Where(h => h.Stat.Expected > 0)
            .OrderByDescending(h => Fmt.Percent(h.Stat.Done, h.Stat.Expected)).ToList();
        var money = await finance.RangeAsync(from, to);
        return new(from, to, today, user.Currency, allGoals.Count, allGoals.Count(g => g.Status == GoalStatus.Completed), allGoals.Count(g => g.Status == GoalStatus.Active),
            completed.Count, completed.Sum(c => c.Minutes), due.Count(d => d.Done), due.Count, habitRows.Sum(h => h.Stat.Done), habitRows.Sum(h => h.Stat.Expected), money.Income, money.Expenses,
            new("Tasks completed per week", "bar", weeks.Select(w => w.ToString("d MMM")).ToList(), [new("Completed", weeks.Select(w => (decimal)completed.Count(c => c.On.Monday() == w)).ToList())]),
            new("Completion rate by month", "line", months.Select(m => m.ToString("MMM yy")).ToList(),
                [new("Completion rate", months.Select(m => { var d = due.Where(x => x.On.MonthStart() == m).ToList(); return (decimal)Fmt.Percent(d.Count(x => x.Done), d.Count); }).ToList())], "%", 220, 100),
            new("Goal progress", "hbar", shown.Select(g => g.Title).ToList(), [new("Progress", shown.Select(g => (decimal)GoalProgress.Percent(g)).ToList())], "%", Math.Max(120, 36 * shown.Count + 40), 100),
            new("Habit consistency", "hbar", habitRows.Select(h => h.Name).ToList(), [new("Consistency", habitRows.Select(h => (decimal)Fmt.Percent(h.Stat.Done, h.Stat.Expected)).ToList())], "%", Math.Max(120, 36 * habitRows.Count + 40), 100),
            money.Trend, money.ByCategory);
    }
}
