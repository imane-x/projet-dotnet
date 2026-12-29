using BloomYear.Data;
using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace BloomYear.Services;

public class TaskService(BloomDbContext db, CurrentUser user)
{
    public const int PageSize = 25;

    public async Task<TaskListVm> ListAsync(TaskFilter f)
    {
        var today = user.Today;
        var sunday = today.Monday().AddDays(6);
        var open = db.Tasks.Where(t => t.Status != TaskState.Completed);
        var q = db.Tasks.AsNoTracking().Include(t => t.Goal).AsQueryable();
        if (f.Status is { } s) q = q.Where(t => t.Status == s);
        else if (f.View == "today") q = q.Where(t => t.DueDate == today || (t.Status == TaskState.Completed && t.CompletedOn == today));
        else if (f.View != "all") q = q.Where(t => t.Status != TaskState.Completed);
        if (f.View == "today" && f.Status != null) q = q.Where(t => t.DueDate == today);
        if (f.View == "week") q = q.Where(t => t.DueDate >= today && t.DueDate <= sunday);
        if (f.View == "overdue") q = q.Where(t => t.DueDate < today && t.Status != TaskState.Completed);
        if (f.Priority is { } p) q = q.Where(t => t.Priority == p);
        if (f.Date is { } d) q = q.Where(t => t.DueDate == d);
        if (f.GoalId is { } g) q = q.Where(t => t.GoalId == g);
        if (!string.IsNullOrWhiteSpace(f.Q)) { var term = f.Q.Trim(); q = q.Where(t => t.Title.Contains(term) || (t.Description != null && t.Description.Contains(term))); }
        q = f.Sort switch
        {
            TaskSort.Priority => q.OrderBy(t => t.Status == TaskState.Completed).ThenByDescending(t => t.Priority).ThenBy(t => t.DueDate == null).ThenBy(t => t.DueDate),
            TaskSort.Newest => q.OrderByDescending(t => t.Id),
            TaskSort.Title => q.OrderBy(t => t.Title).ThenBy(t => t.Id),
            _ => q.OrderBy(t => t.Status == TaskState.Completed).ThenBy(t => t.DueDate == null).ThenBy(t => t.DueDate).ThenByDescending(t => t.Priority).ThenBy(t => t.Id)
        };
        var total = await q.CountAsync();
        var pages = Math.Max(1, (total + PageSize - 1) / PageSize);
        f.Page = Math.Clamp(f.Page, 1, pages);
        return new(f, (await q.Skip((f.Page - 1) * PageSize).Take(PageSize).ToListAsync()).Select(TaskRow.From).ToList(), total, pages,
            await open.CountAsync(t => t.DueDate == today), await open.CountAsync(t => t.DueDate >= today && t.DueDate <= sunday),
            await open.CountAsync(t => t.DueDate < today), await open.CountAsync(), today,
            await db.Goals.OrderBy(g => g.Title).Select(g => new Option(g.Id, g.Title, null)).ToListAsync());
    }

    public async Task<TaskDetailsVm?> DetailsAsync(int id)
    {
        var t = await db.Tasks.AsNoTracking().Include(t => t.Goal).Include(t => t.Milestone).Include(t => t.Blocks).AsSplitQuery()
            .FirstOrDefaultAsync(t => t.Id == id);
        if (t is null) return null;
        var history = await db.TaskHistory.AsNoTracking().Where(h => h.TaskItemId == id).OrderByDescending(h => h.Id).ToListAsync();
        return new(TaskRow.From(t), t.Blocks.OrderBy(b => b.Start).Select(BlockRow.From).ToList(), history.Select(HistoryRow.From).ToList(), user.Today, user.Now);
    }

    public async Task<TaskForm?> FormAsync(int id) => await db.Tasks.AsNoTracking().Where(t => t.Id == id).Select(t => new TaskForm
    {
        Title = t.Title, Description = t.Description, GoalId = t.GoalId, MilestoneId = t.MilestoneId, Category = t.Category, Priority = t.Priority,
        DueDate = t.DueDate, EstimatedMinutes = t.EstimatedMinutes, ActualMinutes = t.ActualMinutes, Status = t.Status
    }).FirstOrDefaultAsync();

    public async Task<List<HistoryRow>> RecentHistoryAsync(TaskAction? action, int take = 100) =>
        (await db.TaskHistory.AsNoTracking().Where(h => action == null || h.Action == action).OrderByDescending(h => h.Id).Take(take).ToListAsync()).Select(HistoryRow.From).ToList();

    public async Task<int> CreateAsync(TaskForm f)
    {
        await CheckLinksAsync(f);
        var t = new TaskItem { Status = f.Status };
        Apply(t, f);
        if (t.Status == TaskState.Completed) Complete(t);
        db.Tasks.Add(t);
        Log(t, TaskAction.Created);
        if (t.Status == TaskState.Completed) Log(t, TaskAction.Completed);
        await db.SaveChangesAsync();
        return t.Id;
    }

    public async Task<bool> UpdateAsync(int id, TaskForm f)
    {
        var t = await db.Tasks.FirstOrDefaultAsync(t => t.Id == id);
        if (t is null) return false;
        await CheckLinksAsync(f);
        if (t.DueDate != f.DueDate) Log(t, TaskAction.Rescheduled, t.DueDate, f.DueDate);
        Apply(t, f);
        ChangeStatus(t, f.Status);
        await db.SaveChangesAsync();
        return true;
    }

    /// <summary>Links coming from a form must exist for this user; the query filter hides everybody else's rows.</summary>
    private async Task CheckLinksAsync(TaskForm f)
    {
        if (f.GoalId is { } g && !await db.Goals.AnyAsync(x => x.Id == g)) throw new RuleException("Choose one of your goals.", nameof(f.GoalId));
        if (f.MilestoneId is { } m && !await db.Milestones.AnyAsync(x => x.Id == m && x.GoalId == f.GoalId))
            throw new RuleException("This milestone does not belong to the chosen goal.", nameof(f.MilestoneId));
    }

    private static void Apply(TaskItem t, TaskForm f)
    {
        t.Title = f.Title.Trim(); t.Description = f.Description?.Trim(); t.GoalId = f.GoalId; t.MilestoneId = f.MilestoneId; t.Category = f.Category;
        t.Priority = f.Priority; t.DueDate = f.DueDate; t.EstimatedMinutes = f.EstimatedMinutes; t.ActualMinutes = f.ActualMinutes;
    }

    public async Task<bool> SetStatusAsync(int id, TaskState status)
    {
        var t = await db.Tasks.FirstOrDefaultAsync(t => t.Id == id);
        if (t is null) return false;
        ChangeStatus(t, status);
        await db.SaveChangesAsync();
        return true;
    }

    private void ChangeStatus(TaskItem t, TaskState status)
    {
        if (t.Status == status) return;
        var was = t.Status;
        t.Status = status;
        if (status == TaskState.Completed) { Complete(t); Log(t, TaskAction.Completed); }
        else if (was == TaskState.Completed) { t.CompletedAt = null; t.CompletedOn = null; Log(t, TaskAction.Reopened); }
        else Log(t, TaskAction.StatusChanged, detail: $"{was.Label()} to {status.Label()}");
    }
    private void Complete(TaskItem t) { t.CompletedAt = user.UtcNow; t.CompletedOn = user.Today; }

    /// <summary>
    /// Changes the due date and records it. Moving to a later date marks the task as postponed.
    /// With <paramref name="clearBlocks"/>, time slots that are still ahead are released.
    /// </summary>
    public async Task<bool> RescheduleAsync(int id, DateOnly date, string? detail = null, bool clearBlocks = false)
    {
        var t = await db.Tasks.Include(t => t.Blocks).FirstOrDefaultAsync(t => t.Id == id);
        if (t is null) return false;
        if (t.Status == TaskState.Completed) throw new RuleException("This task is already completed. Reopen it to change its date.");
        if (t.DueDate == date) return true;
        Log(t, TaskAction.Rescheduled, t.DueDate, date, detail);
        if (t.DueDate is { } old && date > old && t.Status == TaskState.ToDo) t.Status = TaskState.Postponed;
        t.DueDate = date;
        if (clearBlocks) db.Blocks.RemoveRange(t.Blocks.Where(b => b.Start > user.Now));
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<bool> DeleteAsync(int id)
    {
        var t = await db.Tasks.FirstOrDefaultAsync(t => t.Id == id);
        if (t is null) return false;
        db.Tasks.Remove(t);
        await db.SaveChangesAsync();
        return true;
    }

    private void Log(TaskItem t, TaskAction action, DateOnly? from = null, DateOnly? to = null, string? detail = null) =>
        db.TaskHistory.Add(new() { TaskItem = t, TaskTitle = t.Title, Action = action, OldDueDate = from, NewDueDate = to, Detail = detail, OccurredOn = user.Today });
}
