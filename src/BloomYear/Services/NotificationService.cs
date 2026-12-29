using BloomYear.Data;
using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace BloomYear.Services;

/// <summary>
/// Creates notices for the user of the current scope. Each notice has a key describing its cause (task + due date, week, ...);
/// the unique index on (UserId, DedupKey) guarantees that one cause never produces two notices, even if two jobs run at once.
/// </summary>
public class NotificationService(BloomDbContext db, CurrentUser user, ILogger<NotificationService> log)
{
    /// <summary>How long a review reminder is still sent when the server was down at the planned time.</summary>
    private static readonly TimeSpan WeeklyCatchUp = TimeSpan.FromDays(2), MonthlyCatchUp = TimeSpan.FromDays(4);

    public async Task<List<Notification>> GenerateAsync(CancellationToken ct = default)
    {
        var p = await db.NotificationPreferences.AsNoTracking().FirstOrDefaultAsync(ct) ?? new();
        DateTime now = user.Now;
        var today = user.Today;
        var found = new List<Notification>();
        void Add(NotificationType type, string key, string title, string message, string link) =>
            found.Add(new() { Type = type, DedupKey = key, Title = title.Length > 200 ? title[..200] : title, Message = message, Link = link });

        var reminders = await db.Reminders.Include(r => r.CalendarEvent).Where(r => !r.IsDelivered && r.RemindAt <= now).ToListAsync(ct);
        foreach (var r in reminders)
        {
            r.IsDelivered = true;
            if (!p.Events) continue;
            if (r.CalendarEvent is { } e)
                Add(NotificationType.Event, $"reminder-{r.Id}-{r.RemindAt:yyyyMMddHHmm}", e.Title,
                    (e.IsAllDay ? Fmt.Relative(DateOnly.FromDateTime(e.Start), today) : $"{Fmt.Relative(DateOnly.FromDateTime(e.Start), today)} at {e.Start:HH:mm}") + (e.Location is { Length: > 0 } l ? $", {l}" : "") + ".",
                    $"/Calendar?date={e.Start:yyyy-MM-dd}");
            else Add(NotificationType.Reminder, $"reminder-{r.Id}-{r.RemindAt:yyyyMMddHHmm}", r.Title, $"You asked to be reminded on {r.RemindAt:ddd d MMM} at {r.RemindAt:HH:mm}.", $"/Calendar?date={r.RemindAt:yyyy-MM-dd}");
        }

        if (TimeOnly.FromDateTime(now) >= p.DailyTime)
        {
            if (p.TaskDue)
            {
                var limit = today.AddDays(p.TaskLeadDays);
                foreach (var t in await db.Tasks.AsNoTracking().Where(t => t.Status != TaskState.Completed && t.DueDate >= today && t.DueDate <= limit).ToListAsync(ct))
                    Add(NotificationType.TaskDue, $"due-{t.Id}-{t.DueDate:yyyyMMdd}", t.Title, $"Due {Fmt.DayYear(t.DueDate!.Value)}, estimated at {Fmt.Minutes(t.EstimatedMinutes)}.", $"/Tasks/Details/{t.Id}");
            }
            if (p.TaskOverdue)
                foreach (var t in await db.Tasks.AsNoTracking().Where(t => t.Status != TaskState.Completed && t.DueDate < today).ToListAsync(ct))
                    Add(NotificationType.TaskOverdue, $"overdue-{t.Id}-{t.DueDate:yyyyMMdd}", t.Title, $"This was due {Fmt.DayYear(t.DueDate!.Value)}. Complete it or choose a new date.", $"/Tasks/Details/{t.Id}");
            if (p.GoalDue)
            {
                var limit = today.AddDays(p.GoalLeadDays);
                foreach (var g in await db.Goals.AsNoTracking().Where(g => g.Status == GoalStatus.Active && g.TargetDate >= today && g.TargetDate <= limit).ToListAsync(ct))
                    Add(NotificationType.GoalDue, $"goal-{g.Id}-{g.TargetDate:yyyyMMdd}", g.Title, $"The target date is {Fmt.DayYear(g.TargetDate)}.", $"/Goals/Details/{g.Id}");
            }
        }
        if (p.WeeklyReview)
        {
            var day = today;
            while (day.DayOfWeek != p.WeeklyReviewDay) day = day.AddDays(-1);
            var at = day.At(p.ReviewTime);
            // A reminder on Monday to Wednesday is about the week that just ended.
            var week = day.DayOfWeek is DayOfWeek.Monday or DayOfWeek.Tuesday or DayOfWeek.Wednesday ? day.Monday().AddDays(-7) : day.Monday();
            if (now >= at && now - at <= WeeklyCatchUp && !await db.WeeklyReviews.AnyAsync(r => r.WeekStart == week, ct))
                Add(NotificationType.WeeklyReview, $"weekly-{week:yyyyMMdd}", "Time for your weekly review", $"Look back at the week of {Fmt.Day(week)} and choose what matters next.", $"/Reviews/Weekly?week={week:yyyy-MM-dd}");
        }
        if (p.MonthlyReview)
            foreach (var month in new[] { today.MonthStart().AddMonths(-1), today.MonthStart() })
            {
                var at = month.MonthEnd().At(p.ReviewTime);
                if (now >= at && now - at <= MonthlyCatchUp && !await db.MonthlyReviews.AnyAsync(r => r.Year == month.Year && r.Month == month.Month, ct))
                    Add(NotificationType.MonthlyReview, $"monthly-{month:yyyyMM}", "Time for your monthly review", $"{month:MMMM yyyy} is ending. Note what you achieved and learned.", $"/Reviews/Monthly?month={month:yyyy-MM-dd}");
            }

        var keys = found.Select(f => f.DedupKey).ToList();
        var known = (await db.Notifications.Where(n => keys.Contains(n.DedupKey)).Select(n => n.DedupKey).ToListAsync(ct)).ToHashSet();
        var fresh = found.Where(f => !known.Contains(f.DedupKey)).ToList();
        db.Notifications.AddRange(fresh);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex)
        {
            // Another worker inserted the same notice first. Nothing was written; the next run picks up what is still missing.
            log.LogWarning("Notices not saved for one account, will retry: {Error}", ex.InnerException?.GetType().Name ?? ex.GetType().Name);
            db.ChangeTracker.Clear();
            return [];
        }
        return fresh;
    }

    private IQueryable<Notification> Visible => db.Notifications.Where(n => !n.IsDismissed);
    public Task<int> UnreadCountAsync() => Visible.CountAsync(n => !n.IsRead);

    public async Task<NotificationListVm> ListAsync(bool unreadOnly)
    {
        var rows = await Visible.AsNoTracking().Where(n => !unreadOnly || !n.IsRead).OrderByDescending(n => n.Id).Take(200).ToListAsync();
        return new(rows.Select(n => new NotificationRow(n.Id, n.Type, n.Title, n.Message, n.Link, n.IsRead, user.ToLocal(n.CreatedAt))).ToList(), await UnreadCountAsync(), unreadOnly);
    }

    /// <summary>Marks one notice as read and returns where it leads.</summary>
    public async Task<string?> OpenAsync(int id)
    {
        var n = await Visible.FirstOrDefaultAsync(n => n.Id == id);
        if (n is null) return null;
        n.IsRead = true;
        await db.SaveChangesAsync();
        return n.Link ?? "/Notifications";
    }
    public async Task<bool> SetReadAsync(int id, bool read)
    {
        var n = await Visible.FirstOrDefaultAsync(n => n.Id == id);
        if (n is null) return false;
        n.IsRead = read;
        await db.SaveChangesAsync();
        return true;
    }
    public Task MarkAllReadAsync() => Visible.Where(n => !n.IsRead).ExecuteUpdateAsync(s => s.SetProperty(n => n.IsRead, true));
    public async Task<bool> DeleteAsync(int id) => await Visible.Where(n => n.Id == id).ExecuteUpdateAsync(s => s.SetProperty(n => n.IsDismissed, true)) > 0;
    public Task DeleteReadAsync() => Visible.Where(n => n.IsRead).ExecuteUpdateAsync(s => s.SetProperty(n => n.IsDismissed, true));

    public async Task<PreferencesForm> PreferencesAsync()
    {
        var p = await db.NotificationPreferences.AsNoTracking().FirstOrDefaultAsync() ?? new();
        return new()
        {
            TaskDue = p.TaskDue, TaskOverdue = p.TaskOverdue, Events = p.Events, GoalDue = p.GoalDue, WeeklyReview = p.WeeklyReview, MonthlyReview = p.MonthlyReview,
            TaskLeadDays = p.TaskLeadDays, GoalLeadDays = p.GoalLeadDays, DailyTime = p.DailyTime, WeeklyReviewDay = p.WeeklyReviewDay, ReviewTime = p.ReviewTime, EmailEnabled = p.EmailEnabled
        };
    }
    public async Task SavePreferencesAsync(PreferencesForm f)
    {
        var p = await db.NotificationPreferences.FirstOrDefaultAsync() ?? db.NotificationPreferences.Add(new()).Entity;
        (p.TaskDue, p.TaskOverdue, p.Events, p.GoalDue, p.WeeklyReview, p.MonthlyReview) = (f.TaskDue, f.TaskOverdue, f.Events, f.GoalDue, f.WeeklyReview, f.MonthlyReview);
        (p.TaskLeadDays, p.GoalLeadDays, p.DailyTime, p.WeeklyReviewDay, p.ReviewTime, p.EmailEnabled) = (f.TaskLeadDays, f.GoalLeadDays, f.DailyTime, f.WeeklyReviewDay, f.ReviewTime, f.EmailEnabled);
        await db.SaveChangesAsync();
    }
}
