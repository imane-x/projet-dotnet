using BloomYear.Data;
using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace BloomYear.Services;

/// <summary>Shape expected by FullCalendar. Id is prefixed by the kind of record.</summary>
public record CalendarItem(string Id, string Title, string Start, string? End, bool AllDay, bool Editable, bool DurationEditable, string[] ClassNames, object ExtendedProps);

public class CalendarService(BloomDbContext db, CurrentUser user, TaskService tasks, PlanningService planning)
{
    private const string Iso = "yyyy-MM-ddTHH:mm:ss";

    public async Task<List<CalendarItem>> FeedAsync(DateOnly from, DateOnly to, ISet<string> kinds)
    {
        if (to.DayNumber - from.DayNumber > 400) to = from.AddDays(400);
        DateTime a = from.Midnight(), z = to.Midnight();
        var items = new List<CalendarItem>();
        if (kinds.Contains("event"))
            items.AddRange((await db.Events.AsNoTracking().Where(e => e.End > a && e.Start < z).ToListAsync()).Select(e => new CalendarItem(
                $"event-{e.Id}", e.Title, e.IsAllDay ? e.Start.ToString("yyyy-MM-dd") : e.Start.ToString(Iso), e.IsAllDay ? e.End.ToString("yyyy-MM-dd") : e.End.ToString(Iso),
                e.IsAllDay, true, true, e.IsImportant ? ["ev-event", "ev-important"] : ["ev-event"], new { kind = "event", id = e.Id })));
        if (kinds.Contains("task"))
            items.AddRange((await db.Tasks.AsNoTracking().Where(t => t.DueDate >= from && t.DueDate < to).ToListAsync()).Select(t =>
            {
                var done = t.Status == TaskState.Completed;
                return new CalendarItem($"task-{t.Id}", t.Title, t.DueDate!.Value.ToString("yyyy-MM-dd"), null, true, !done, false,
                    done ? ["ev-task", "ev-done"] : ["ev-task"], new { kind = "task", id = t.Id, url = $"/Tasks/Details/{t.Id}" });
            }));
        if (kinds.Contains("block"))
            items.AddRange((await db.Blocks.AsNoTracking().Include(b => b.TaskItem).Where(b => b.End > a && b.Start < z).ToListAsync()).Select(b => new CalendarItem(
                $"block-{b.Id}", b.TaskItem.Title, b.Start.ToString(Iso), b.End.ToString(Iso), false, b.TaskItem.Status != TaskState.Completed, true,
                b.TaskItem.Status == TaskState.Completed ? ["ev-block", "ev-done"] : ["ev-block"], new { kind = "block", id = b.Id, url = $"/Tasks/Details/{b.TaskItemId}" })));
        if (kinds.Contains("goal"))
            items.AddRange((await db.Goals.AsNoTracking().Where(g => g.TargetDate >= from && g.TargetDate < to && (g.Status == GoalStatus.Active || g.Status == GoalStatus.Paused || g.Status == GoalStatus.Completed)).ToListAsync())
                .Select(g => new CalendarItem($"goal-{g.Id}", g.Title, g.TargetDate.ToString("yyyy-MM-dd"), null, true, false, false, ["ev-goal"], new { kind = "goal", id = g.Id, url = $"/Goals/Details/{g.Id}" })));
        if (kinds.Contains("reminder"))
            items.AddRange((await db.Reminders.AsNoTracking().Where(r => r.CalendarEventId == null && r.RemindAt >= a && r.RemindAt < z).ToListAsync())
                .Select(r => new CalendarItem($"reminder-{r.Id}", r.Title, r.RemindAt.ToString(Iso), null, false, !r.IsDelivered, false, ["ev-reminder"], new { kind = "reminder", id = r.Id })));
        return items;
    }

    public Task<EventForm?> FindAsync(int id) => db.Events.AsNoTracking().Where(e => e.Id == id).Select(e => new EventForm
    {
        Title = e.Title, Description = e.Description, Location = e.Location, Category = e.Category, Start = e.Start, End = e.End, IsAllDay = e.IsAllDay,
        IsImportant = e.IsImportant, ReminderMinutesBefore = e.ReminderMinutesBefore
    }).FirstOrDefaultAsync();

    public async Task<int> SaveEventAsync(int? id, EventForm f)
    {
        var e = id is null ? new CalendarEvent() : await db.Events.Include(e => e.Reminders).FirstOrDefaultAsync(e => e.Id == id);
        if (e is null) return 0;
        e.Title = f.Title.Trim(); e.Description = f.Description?.Trim(); e.Location = f.Location?.Trim(); e.Category = f.Category; e.IsAllDay = f.IsAllDay;
        e.IsImportant = f.IsImportant; e.ReminderMinutesBefore = f.ReminderMinutesBefore; e.Start = f.Start; e.End = f.End;
        SyncReminder(e);
        if (id is null) db.Events.Add(e);
        await db.SaveChangesAsync();
        return e.Id;
    }

    /// <summary>An event has at most one reminder; it follows the event when that moves.</summary>
    private void SyncReminder(CalendarEvent e)
    {
        var r = e.Reminders.FirstOrDefault();
        if (e.ReminderMinutesBefore is not { } before) { if (r != null) db.Reminders.Remove(r); return; }
        var at = e.Start.AddMinutes(-before);
        if (r is null) e.Reminders.Add(r = new() { RemindAt = at, IsDelivered = e.Start < user.Now });
        else if (r.RemindAt != at) { r.RemindAt = at; r.IsDelivered = e.Start < user.Now; }
        r.Title = e.Title;
    }

    public async Task<bool> DeleteEventAsync(int id)
    {
        var e = await db.Events.FirstOrDefaultAsync(e => e.Id == id);
        if (e is null) return false;
        db.Events.Remove(e);
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<int> AddReminderAsync(ReminderForm f)
    {
        if (f.RemindAt <= user.Now) throw new RuleException("Choose a time in the future.", nameof(f.RemindAt));
        var r = new Reminder { Title = f.Title.Trim(), RemindAt = f.RemindAt };
        db.Reminders.Add(r);
        await db.SaveChangesAsync();
        return r.Id;
    }
    public async Task<bool> DeleteReminderAsync(int id)
    {
        var r = await db.Reminders.FirstOrDefaultAsync(r => r.Id == id);
        if (r is null) return false;
        db.Reminders.Remove(r);
        await db.SaveChangesAsync();
        return true;
    }

    /// <summary>Handles a drag or resize in the calendar.</summary>
    public async Task<bool> MoveAsync(string kind, int id, MoveForm f)
    {
        switch (kind)
        {
            case "task": return await tasks.RescheduleAsync(id, DateOnly.FromDateTime(f.Start), "Moved in the calendar");
            case "block":
                if (f.AllDay) throw new RuleException("A time slot needs a start time. Drop it on an hour of the day.");
                return await planning.MoveBlockAsync(id, f.Start, f.End);
            case "reminder":
                var r = await db.Reminders.FirstOrDefaultAsync(r => r.Id == id);
                if (r is null) return false;
                if (f.Start <= user.Now) throw new RuleException("A reminder must be in the future.");
                r.RemindAt = f.Start;
                await db.SaveChangesAsync();
                return true;
            case "event":
                var e = await db.Events.Include(e => e.Reminders).FirstOrDefaultAsync(e => e.Id == id);
                if (e is null) return false;
                // FullCalendar sends no end when an event changes between all-day and timed: use its default length.
                var end = f.End ?? (f.AllDay != e.IsAllDay ? (f.AllDay ? f.Start.AddDays(1) : f.Start.AddHours(1)) : f.Start + (e.End - e.Start));
                if (end <= f.Start) throw new RuleException("The end must be after the start.");
                e.Start = f.Start; e.End = end; e.IsAllDay = f.AllDay;
                SyncReminder(e);
                await db.SaveChangesAsync();
                return true;
            default: return false;
        }
    }
}
