using BloomYear.Data;
using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace BloomYear.Services;

/// <summary>Weekly plan, plan suggestions and Reality Check. Loads data, then delegates the rules to SchedulingService.</summary>
public class PlanningService(BloomDbContext db, CurrentUser user, SchedulingService scheduler, TaskService tasks)
{
    private const int HorizonDays = 27;

    private record Context(List<Window> Windows, List<CalendarEvent> Events, List<ScheduledBlock> Blocks, List<TaskItem> OpenTasks, DateTime Now)
    {
        public IEnumerable<TimeRange> EventBusy => Events.Where(e => !e.IsAllDay).Select(e => new TimeRange(e.Start, e.End));
        public IEnumerable<TimeRange> AllBusy => EventBusy.Concat(Blocks.Select(b => new TimeRange(b.Start, b.End)));
    }

    private async Task<Context> LoadAsync(DateOnly from, DateOnly to)
    {
        DateTime a = from.Midnight(), z = to.AddDays(1).Midnight();
        return new(
            await db.Availability.Select(x => new Window(x.Day, x.Start, x.End)).ToListAsync(),
            await db.Events.AsNoTracking().Where(e => e.End > a && e.Start < z).OrderBy(e => e.Start).ToListAsync(),
            await db.Blocks.AsNoTracking().Include(b => b.TaskItem).Where(b => b.End > a && b.Start < z).OrderBy(b => b.Start).ToListAsync(),
            await db.Tasks.AsNoTracking().Include(t => t.Blocks).Include(t => t.Goal).Where(t => t.Status != TaskState.Completed).ToListAsync(),
            user.Now);
    }

    /// <summary>
    /// Work of a task that has no slot yet: estimate minus upcoming slots. Past slots count as work done only when the
    /// task is marked "In progress"; otherwise the session is considered missed and the time is needed again.
    /// </summary>
    public static int UnplannedMinutes(TaskItem t, DateTime now) => t.Status == TaskState.Completed ? 0 :
        Math.Max(0, t.EstimatedMinutes - t.Blocks.Where(b => b.End > now || t.Status == TaskState.InProgress).Sum(b => b.Minutes));

    private static DateTime RoundUp(DateTime t) { var m = (t.Minute + 14) / 15 * 15; return new DateTime(t.Year, t.Month, t.Day, t.Hour, 0, 0).AddMinutes(t.Second > 0 && t.Minute % 15 == 0 ? m + 15 : m); }

    private List<DayPlan> Days(Context c, DateOnly start, DateOnly today) => start.To(start.AddDays(6)).Select(day =>
    {
        var past = day < today;
        var from = day == today ? c.Now : day.Midnight();
        var available = scheduler.FreeTime(c.Windows, c.EventBusy, day, day, from).Sum(f => f.Minutes);
        var free = past ? [] : scheduler.FreeTime(c.Windows, c.AllBusy, day, day, from).Where(f => f.Minutes >= 5).ToList();
        var blocks = c.Blocks.Where(b => DateOnly.FromDateTime(b.Start) == day).ToList();
        // Overdue work is counted today, because today is the first day on which it can still be done.
        var due = past ? [] : c.OpenTasks.Where(t => (t.DueDate == day || (day == today && t.DueDate < today)) && UnplannedMinutes(t, c.Now) > 0).ToList();
        var planned = blocks.Where(b => past || (b.End > from && b.TaskItem.Status != TaskState.Completed)).Sum(b => (int)(b.End - (b.Start > from ? b.Start : from)).TotalMinutes)
            + due.Sum(t => UnplannedMinutes(t, c.Now));
        return new DayPlan(day, blocks.Select(BlockRow.From).ToList(), c.Events.Where(e => DateOnly.FromDateTime(e.Start) <= day && e.End > day.Midnight()).Select(EventRow.From).ToList(),
            due.Select(TaskRow.From).ToList(), available, planned,
            free.Select(f => new TimeRangeVm(f.Start, f.End)).ToList(), past);
    }).ToList();

    /// <summary>Work each task requires within the week: its slots of that week plus its unplanned time if it is due by then.</summary>
    private static List<WorkItem> WeekWork(Context c, DateOnly start, DateOnly today)
    {
        var end = start.AddDays(6);
        var from = start <= today ? c.Now : start.Midnight();
        return c.OpenTasks.Select(t =>
        {
            var slots = t.Blocks.Where(b => b.End > from && DateOnly.FromDateTime(b.Start) <= end).Sum(b => (int)(b.End - (b.Start > from ? b.Start : from)).TotalMinutes);
            var dueNow = t.DueDate <= end && (t.DueDate >= start || start <= today);
            return new WorkItem(t.Id, t.Title, t.Priority, t.DueDate < today ? today : t.DueDate, slots + (dueNow ? UnplannedMinutes(t, c.Now) : 0));
        }).Where(w => w.Minutes > 0).ToList();
    }

    public async Task<WeekPlanVm> WeekAsync(DateOnly anyDay)
    {
        var start = anyDay.Monday();
        var today = user.Today;
        var c = await LoadAsync(start, start.AddDays(6));
        var days = Days(c, start, today);
        var unplanned = c.OpenTasks.Where(t => UnplannedMinutes(t, c.Now) > 0)
            .OrderBy(t => t.DueDate ?? DateOnly.MaxValue).ThenByDescending(t => t.Priority).ToList();
        var suggestions = await db.Suggestions.AsNoTracking().Include(s => s.TaskItem)
            .Where(s => s.Status == SuggestionStatus.Pending && s.Kind == SuggestionKind.TimeBlock && s.WeekStart == start).OrderBy(s => s.Start).ToListAsync();
        return new(start, today, days, suggestions.Select(s => new SuggestionRow(s.Id, s.TaskItemId, s.TaskItem.Title, s.Start!.Value, s.End!.Value, s.NewDueDate, s.Reason)).ToList(),
            unplanned.Select(TaskRow.From).ToList(), unplanned.ToDictionary(t => t.Id, t => UnplannedMinutes(t, c.Now)), c.Windows.Count > 0,
            days.Where(d => !d.IsPast).Sum(d => d.AvailableMinutes), start.AddDays(6) < today ? 0 : WeekWork(c, start, today).Sum(w => w.Minutes));
    }

    public async Task<AvailabilityForm> AvailabilityAsync() => new()
    {
        Rows = (await db.Availability.AsNoTracking().ToListAsync()).OrderBy(a => ((int)a.Day + 6) % 7).ThenBy(a => a.Start)
            .Select(a => new AvailabilityRow { Day = a.Day, Start = a.Start, End = a.End }).ToList()
    };

    public async Task SaveAvailabilityAsync(AvailabilityForm f)
    {
        var rows = f.Rows.Where(r => r.Start != null || r.End != null).ToList();
        if (rows.Count > 50) throw new RuleException("That is too many time windows. Keep it to 50 or fewer.");
        foreach (var r in rows)
        {
            if (r.Start is null || r.End is null) throw new RuleException($"{r.Day}: enter both a start and an end time.");
            if (r.End <= r.Start) throw new RuleException($"{r.Day}: the end time must be after the start time.");
        }
        foreach (var g in rows.GroupBy(r => r.Day))
            if (scheduler.Overlaps(g, r => new(DateOnly.MinValue.At(r.Start!.Value), DateOnly.MinValue.At(r.End!.Value))).Count > 0)
                throw new RuleException($"{g.Key}: two time windows overlap.");
        db.Availability.RemoveRange(await db.Availability.ToListAsync());
        db.Availability.AddRange(rows.Select(r => new AvailabilitySlot { Day = r.Day, Start = r.Start!.Value, End = r.End!.Value }));
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Replaces the pending proposals of the week by a fresh plan. The schedule itself is not touched.
    /// Returns the work for which no time exists in the next four weeks.
    /// </summary>
    public async Task<(int Proposed, List<Unplaced> Unplaced)> SuggestAsync(DateOnly anyDay)
    {
        var start = anyDay.Monday();
        var today = user.Today;
        var end = start.AddDays(6);
        if (end < today) throw new RuleException("This week is over. Choose the current week or a later one.");
        var c = await LoadAsync(start, start.AddDays(HorizonDays));
        if (c.Windows.Count == 0) throw new RuleException("Set your weekly availability first, so BloomYear knows when you can work.");
        var notBefore = start <= today ? RoundUp(c.Now) : start.Midnight();
        var free = scheduler.FreeTime(c.Windows, c.AllBusy, start, start.AddDays(HorizonDays), notBefore);
        var work = c.OpenTasks.Where(t => t.DueDate is null || t.DueDate <= end.AddDays(7)).Where(t => t.Goal is null || t.Goal.Status == GoalStatus.Active)
            .Select(t => new WorkItem(t.Id, t.Title, t.Priority, t.DueDate < today ? today : t.DueDate, UnplannedMinutes(t, c.Now)));
        var plan = scheduler.Schedule(work, free);

        db.Suggestions.RemoveRange(await db.Suggestions.Where(s => s.Status == SuggestionStatus.Pending && s.Kind == SuggestionKind.TimeBlock).ToListAsync());
        // Later weeks are planned when they come, except for work that misses its deadline: the user must know now.
        var keep = plan.Placements.Where(p => p.AfterDeadline || DateOnly.FromDateTime(p.Start) <= end).ToList();
        foreach (var p in keep)
            db.Suggestions.Add(new()
            {
                TaskItemId = p.TaskId, Kind = SuggestionKind.TimeBlock, Start = p.Start, End = p.End, Reason = p.Reason, WeekStart = start,
                NewDueDate = p.AfterDeadline ? DateOnly.FromDateTime(p.Start) : null
            });
        await db.SaveChangesAsync();
        return (keep.Count, plan.Unplaced);
    }

    public async Task<bool> AcceptAsync(int id, DateTime? start = null, int? minutes = null)
    {
        var s = await db.Suggestions.FirstOrDefaultAsync(s => s.Id == id && s.Status == SuggestionStatus.Pending && s.Kind == SuggestionKind.TimeBlock);
        if (s is null) return false;
        var from = start ?? s.Start!.Value;
        var to = from.AddMinutes(minutes ?? (s.End!.Value - s.Start!.Value).TotalMinutes);
        await AddBlockAsync(s.TaskItemId, from, to);
        s.Start = from; s.End = to; s.Status = SuggestionStatus.Accepted;
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<(int Accepted, int Skipped)> AcceptAllAsync(DateOnly weekStart)
    {
        var ids = await db.Suggestions.Where(s => s.Status == SuggestionStatus.Pending && s.Kind == SuggestionKind.TimeBlock && s.WeekStart == weekStart)
            .OrderBy(s => s.Start).Select(s => s.Id).ToListAsync();
        int ok = 0, skipped = 0;
        foreach (var id in ids)
            try { await AcceptAsync(id); ok++; } catch (RuleException) { skipped++; }
        return (ok, skipped);
    }

    public async Task<bool> RejectAsync(int id)
    {
        var s = await db.Suggestions.FirstOrDefaultAsync(s => s.Id == id && s.Status == SuggestionStatus.Pending);
        if (s is null) return false;
        s.Status = SuggestionStatus.Rejected;
        await db.SaveChangesAsync();
        return true;
    }

    public async Task RejectAllAsync(DateOnly weekStart)
    {
        foreach (var s in await db.Suggestions.Where(s => s.Status == SuggestionStatus.Pending && s.WeekStart == weekStart).ToListAsync()) s.Status = SuggestionStatus.Rejected;
        await db.SaveChangesAsync();
    }

    /// <summary>Places a task in a slot after checking conflicts. A slot after the due date moves the due date with it.</summary>
    public async Task AddBlockAsync(int taskId, DateTime start, DateTime end)
    {
        var task = await db.Tasks.FirstOrDefaultAsync(t => t.Id == taskId) ?? throw new RuleException("This task no longer exists.");
        if (task.Status == TaskState.Completed) throw new RuleException("This task is already completed.");
        if (start < user.Now) throw new RuleException("This time has already passed. Choose a later one.");
        await CheckFreeAsync(start, end, null);
        db.Blocks.Add(new() { TaskItemId = taskId, Start = start, End = end });
        await db.SaveChangesAsync();
        var day = DateOnly.FromDateTime(start);
        if (task.DueDate is { } due && day > due) await tasks.RescheduleAsync(taskId, day, "Time slot chosen after the deadline");
    }

    private async Task CheckFreeAsync(DateTime start, DateTime end, int? exceptBlock)
    {
        if (end <= start) throw new RuleException("The end must be after the start.");
        var block = await db.Blocks.Include(b => b.TaskItem).FirstOrDefaultAsync(b => b.Id != exceptBlock && b.Start < end && b.End > start);
        if (block != null) throw new RuleException($"This overlaps with \"{block.TaskItem.Title}\" ({block.Start:HH:mm} to {block.End:HH:mm}). Choose another time.");
        var ev = await db.Events.FirstOrDefaultAsync(e => !e.IsAllDay && e.Start < end && e.End > start);
        if (ev != null) throw new RuleException($"This overlaps with the event \"{ev.Title}\" ({ev.Start:HH:mm} to {ev.End:HH:mm}). Choose another time.");
    }

    public async Task<bool> MoveBlockAsync(int id, DateTime start, DateTime? end)
    {
        var b = await db.Blocks.FirstOrDefaultAsync(b => b.Id == id);
        if (b is null) return false;
        var to = end ?? start.AddMinutes(b.Minutes);
        await CheckFreeAsync(start, to, id);
        b.Start = start; b.End = to;
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<bool> RemoveBlockAsync(int id)
    {
        var b = await db.Blocks.FirstOrDefaultAsync(b => b.Id == id);
        if (b is null) return false;
        db.Blocks.Remove(b);
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<RealityCheckVm> RealityCheckAsync(DateOnly anyDay)
    {
        var today = user.Today;
        var start = anyDay.Monday();
        if (start < today.Monday()) start = today.Monday();
        var end = start.AddDays(6);
        var c = await LoadAsync(start, start.AddDays(HorizonDays));
        var days = Days(c, start, today);
        var work = WeekWork(c, start, today);
        var from = start <= today ? c.Now : start.Midnight();
        var free = scheduler.FreeTime(c.Windows, c.EventBusy, start, end, from);
        var weekly = c.Windows.Sum(w => (int)(w.End - w.Start).TotalMinutes);
        int available = free.Sum(f => f.Minutes), demand = work.Sum(w => w.Minutes), excess = demand - available;
        var findings = new List<Finding>();

        var conflicts = scheduler.DeadlineConflicts(work.Where(w => w.Due <= end), free).Where(x => x.Titles.Count > 1).ToList();
        // The totals are cumulative, so one shortage reappears at every later deadline: show the first and the largest only.
        var shown = conflicts.Take(1).Concat(conflicts.OrderByDescending(x => x.NeededMinutes - x.FreeMinutes).Take(1)).Distinct().ToList();
        foreach (var x in shown)
            findings.Add(new("serious", $"Deadlines compete around {Fmt.Day(x.Due)}",
                $"{Fmt.Plural(x.Titles.Count, "task")} due by then require {Fmt.Minutes(x.NeededMinutes)}, with {Fmt.Minutes(x.FreeMinutes)} free: {string.Join(", ", x.Titles.Take(4))}{(x.Titles.Count > 4 ? ", and more" : "")}."));
        foreach (var w in work)
        {
            var have = free.Where(f => w.Due is null || DateOnly.FromDateTime(f.Start) <= w.Due).Sum(f => f.Minutes);
            // Without any free time the shared conflict above already says it.
            if (w.Minutes > have && (have > 0 || !shown.Any(x => x.Titles.Contains(w.Title)))) findings.Add(new("serious", $"\"{w.Title}\" needs more time than you have",
                $"It requires {Fmt.Minutes(w.Minutes)}, and only {Fmt.Minutes(have)} are free{(w.Due is { } d && d <= end ? $" up to {Fmt.Day(d)}" : " this week")}."));
        }
        foreach (var d in days.Where(d => !d.IsPast && d.IsOverloaded))
            findings.Add(new("warning", $"{Fmt.Day(d.Date)} is overloaded", $"{Fmt.Minutes(d.PlannedMinutes)} of work for {Fmt.Minutes(d.AvailableMinutes)} of available time."));
        var entries = c.Blocks.Where(b => b.End > from && b.Start < end.AddDays(1).Midnight()).Select(b => (Name: b.TaskItem.Title, R: new TimeRange(b.Start, b.End)))
            .Concat(c.Events.Where(e => !e.IsAllDay && e.End > from && e.Start < end.AddDays(1).Midnight()).Select(e => (Name: e.Title, R: new TimeRange(e.Start, e.End))));
        foreach (var (a, b) in scheduler.Overlaps(entries, x => x.R))
            findings.Add(new("warning", $"\"{a.Name}\" and \"{b.Name}\" overlap", $"Both take place on {Fmt.Day(DateOnly.FromDateTime(b.R.Start))} around {b.R.Start:HH:mm}."));

        var moves = new List<Move>();
        if (c.Windows.Count > 0)
        {
            var (candidates, over, periodEnd) = (work, excess, end);
            if (over <= 0 && conflicts.FirstOrDefault() is { } first)
                (candidates, over, periodEnd) = (work.Where(w => w.Due <= first.Due).ToList(), first.NeededMinutes - first.FreeMinutes, first.Due);
            if (over > 0)
            {
                // Room in later weeks is what remains once the work already due there has been placed.
                var laterFree = scheduler.FreeTime(c.Windows, c.AllBusy, periodEnd.AddDays(1), start.AddDays(HorizonDays), periodEnd.AddDays(1).Midnight());
                var laterWork = c.OpenTasks.Where(t => t.DueDate > periodEnd).Select(t => new WorkItem(t.Id, t.Title, t.Priority, t.DueDate, UnplannedMinutes(t, c.Now)));
                var rejected = (await db.Suggestions.Where(s => s.Kind == SuggestionKind.Reschedule && s.Status == SuggestionStatus.Rejected && s.WeekStart == start)
                    .Select(s => s.TaskItemId).ToListAsync()).ToHashSet();
                moves = scheduler.SuggestMoves(candidates, over, periodEnd, scheduler.Schedule(laterWork, laterFree).Remaining, rejected);
            }
        }
        var scope = start <= today ? "for the rest of this week" : "that week";
        var verdict = c.Windows.Count == 0 ? "Set your weekly availability to compare it with your workload."
            : excess > 0 ? $"Your current schedule requires {Fmt.Minutes(demand)}, but you only have {Fmt.Minutes(available)} available {scope}. Consider rescheduling some lower-priority tasks."
            : findings.Count > 0 ? $"The total fits ({Fmt.Minutes(demand)} of work, {Fmt.Minutes(available)} available {scope}), but its distribution needs attention."
            : demand == 0 ? $"Nothing is due or planned {scope}. You have {Fmt.Minutes(available)} available."
            : $"Your plan is realistic: {Fmt.Minutes(demand)} of work for {Fmt.Minutes(available)} available {scope}.";
        return new(start, today, c.Windows.Count > 0, weekly, available, demand, days, findings, moves, verdict);
    }

    /// <summary>Records the user's answer to a recommendation. Only an accepted one changes the task.</summary>
    public async Task<bool> DecideMoveAsync(int taskId, DateOnly weekStart, DateOnly newDate, bool accept)
    {
        if (!await db.Tasks.AnyAsync(t => t.Id == taskId)) return false;
        if (accept)
        {
            if (newDate < user.Today) throw new RuleException("Choose today or a later date.");
            await tasks.RescheduleAsync(taskId, newDate, "Reality Check recommendation", clearBlocks: true);
        }
        db.Suggestions.Add(new()
        {
            TaskItemId = taskId, Kind = SuggestionKind.Reschedule, Status = accept ? SuggestionStatus.Accepted : SuggestionStatus.Rejected,
            NewDueDate = newDate, WeekStart = weekStart.Monday(), Reason = "Reality Check"
        });
        await db.SaveChangesAsync();
        return true;
    }
}
