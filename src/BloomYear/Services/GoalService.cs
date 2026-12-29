using BloomYear.Data;
using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace BloomYear.Services;

/// <summary>
/// The one and only progress calculation.
/// Completed goal: 100. Measured goal: current / target. Otherwise: completed steps / all steps, where a step is every
/// task of the goal plus every milestone that has no tasks of its own (a milestone with tasks is counted through them).
/// </summary>
public static class GoalProgress
{
    public static (int Done, int Total) Steps(Goal g)
    {
        var bare = g.Milestones.Where(m => m.Tasks.Count == 0).ToList();
        return (g.Tasks.Count(t => t.Status == TaskState.Completed) + bare.Count(m => m.IsCompleted), g.Tasks.Count + bare.Count);
    }
    public static int Percent(Goal g)
    {
        if (g.Status == GoalStatus.Completed) return 100;
        if (g.ProgressMode == ProgressMode.Measured)
            return g.TargetValue is > 0 ? (int)Math.Clamp(Math.Floor(100 * (g.CurrentValue ?? 0) / g.TargetValue.Value), 0, 100) : 0;
        var (done, total) = Steps(g);
        return total == 0 ? 0 : 100 * done / total;
    }
}

public class GoalService(BloomDbContext db, CurrentUser user)
{
    private static readonly Dictionary<GoalStatus, GoalStatus[]> Allowed = new()
    {
        [GoalStatus.Draft] = [GoalStatus.Active, GoalStatus.Archived],
        [GoalStatus.Active] = [GoalStatus.Paused, GoalStatus.Completed, GoalStatus.Abandoned, GoalStatus.Archived],
        [GoalStatus.Paused] = [GoalStatus.Active, GoalStatus.Completed, GoalStatus.Abandoned, GoalStatus.Archived],
        [GoalStatus.Completed] = [GoalStatus.Active, GoalStatus.Archived],
        [GoalStatus.Abandoned] = [GoalStatus.Active, GoalStatus.Archived],
        [GoalStatus.Archived] = [GoalStatus.Active],
    };

    public IQueryable<Goal> WithSteps() => db.Goals.Include(g => g.Tasks).Include(g => g.Milestones).ThenInclude(m => m.Tasks).AsSplitQuery();

    public GoalCardVm Card(Goal g)
    {
        var (done, total) = GoalProgress.Steps(g);
        return new(g.Id, g.Title, g.Category, g.Priority, g.Status, g.TargetDate, GoalProgress.Percent(g), done, total, g.ExpectedResult,
            g.Status == GoalStatus.Active && g.TargetDate < user.Today);
    }

    public async Task<GoalListVm> ListAsync(GoalStatus? status, LifeCategory? category)
    {
        var counts = await db.Goals.GroupBy(g => g.Status).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);
        var q = WithSteps().AsNoTracking();
        q = status is { } s ? q.Where(g => g.Status == s) : q.Where(g => g.Status != GoalStatus.Archived);
        if (category is { } c) q = q.Where(g => g.Category == c);
        var goals = await q.OrderBy(g => g.TargetDate).ToListAsync();
        return new(goals.OrderBy(g => g.Status is GoalStatus.Active ? 0 : 1).Select(Card).ToList(), status, category, counts);
    }

    public Task<List<Option>> OptionsAsync(int? include = null) => db.Goals
        .Where(g => g.Status == GoalStatus.Active || g.Status == GoalStatus.Paused || g.Status == GoalStatus.Draft || g.Id == include)
        .OrderBy(g => g.Title).Select(g => new Option(g.Id, g.Title, null)).ToListAsync();
    public Task<List<Option>> MilestoneOptionsAsync() => db.Milestones.OrderBy(m => m.SortOrder).Select(m => new Option(m.Id, m.Title, m.GoalId)).ToListAsync();

    public async Task<GoalDetailsVm?> DetailsAsync(int id)
    {
        var g = await WithSteps().AsNoTracking().FirstOrDefaultAsync(g => g.Id == id);
        if (g is null) return null;
        static List<TaskRow> Rows(IEnumerable<TaskItem> tasks) =>
            tasks.OrderBy(t => t.Status == TaskState.Completed).ThenBy(t => t.DueDate ?? DateOnly.MaxValue).Select(TaskRow.From).ToList();
        return new(ToForm(g), Card(g), NextStatuses(g.Status),
            g.Milestones.OrderBy(m => m.DueDate ?? DateOnly.MaxValue).ThenBy(m => m.SortOrder).Select(m => new MilestoneRow(m.Id, m.Title, m.DueDate, m.IsDone, Rows(m.Tasks))).ToList(),
            Rows(g.Tasks.Where(t => t.MilestoneId == null)),
            user.Today, g.Tasks.Where(t => t.Status != TaskState.Completed).Sum(t => t.EstimatedMinutes));
    }

    public async Task<GoalForm?> FormAsync(int id) => await db.Goals.AsNoTracking().FirstOrDefaultAsync(g => g.Id == id) is { } g ? ToForm(g) : null;

    private static GoalForm ToForm(Goal g) => new()
    {
        Title = g.Title, Description = g.Description, Category = g.Category, Priority = g.Priority, StartDate = g.StartDate, TargetDate = g.TargetDate,
        ExpectedResult = g.ExpectedResult, WeeklyHours = g.WeeklyHours, IsDraft = g.Status == GoalStatus.Draft, ProgressMode = g.ProgressMode,
        TargetValue = g.TargetValue, CurrentValue = g.CurrentValue, Unit = g.Unit
    };

    public async Task<int> CreateAsync(GoalForm f)
    {
        var g = new Goal { Status = f.IsDraft ? GoalStatus.Draft : GoalStatus.Active };
        Apply(g, f);
        g.YearPlan = await YearPlanAsync(f.TargetDate.Year);
        db.Goals.Add(g);
        await db.SaveChangesAsync();
        return g.Id;
    }

    public async Task<bool> UpdateAsync(int id, GoalForm f)
    {
        var g = await db.Goals.FirstOrDefaultAsync(g => g.Id == id);
        if (g is null) return false;
        Apply(g, f);
        if (g.Status == GoalStatus.Draft && !f.IsDraft) g.Status = GoalStatus.Active;
        else if (g.Status == GoalStatus.Active && f.IsDraft) g.Status = GoalStatus.Draft;
        g.YearPlan = await YearPlanAsync(f.TargetDate.Year);
        await db.SaveChangesAsync();
        return true;
    }

    private static void Apply(Goal g, GoalForm f)
    {
        g.Title = f.Title.Trim(); g.Description = f.Description?.Trim(); g.Category = f.Category; g.Priority = f.Priority;
        g.StartDate = f.StartDate; g.TargetDate = f.TargetDate; g.ExpectedResult = f.ExpectedResult?.Trim(); g.WeeklyHours = f.WeeklyHours;
        g.ProgressMode = f.ProgressMode; g.TargetValue = f.TargetValue; g.CurrentValue = f.CurrentValue; g.Unit = f.Unit?.Trim();
    }

    /// <summary>A goal belongs to the year plan of its target date; the plan is created on first use.</summary>
    public async Task<YearPlan> YearPlanAsync(int year)
    {
        var plan = db.YearPlans.Local.FirstOrDefault(y => y.Year == year) ?? await db.YearPlans.FirstOrDefaultAsync(y => y.Year == year);
        if (plan is null) db.YearPlans.Add(plan = new() { Year = year });
        return plan;
    }

    public static IReadOnlyList<GoalStatus> NextStatuses(GoalStatus s) => Allowed[s];

    public async Task<bool> SetStatusAsync(int id, GoalStatus status)
    {
        var g = await db.Goals.FirstOrDefaultAsync(g => g.Id == id);
        if (g is null) return false;
        if (g.Status == status) return true;
        if (!Allowed[g.Status].Contains(status)) throw new RuleException($"A goal that is {g.Status.Label().ToLower()} cannot become {status.Label().ToLower()}.");
        g.Status = status;
        if (status == GoalStatus.Completed) g.CompletedOn = user.Today;
        else if (status != GoalStatus.Archived) g.CompletedOn = null;
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<bool> SetValueAsync(int id, decimal value)
    {
        var g = await db.Goals.FirstOrDefaultAsync(g => g.Id == id);
        if (g is null) return false;
        if (value is < 0 or > 999999999) throw new RuleException("Enter a number of zero or more.");
        g.CurrentValue = value;
        await db.SaveChangesAsync();
        return true;
    }

    /// <summary>Deletes the goal and its milestones. Its tasks are kept without a goal unless asked otherwise.</summary>
    public async Task<bool> DeleteAsync(int id, bool withTasks)
    {
        var g = await WithSteps().FirstOrDefaultAsync(g => g.Id == id);
        if (g is null) return false;
        foreach (var t in g.Tasks.ToList())
            if (withTasks) db.Tasks.Remove(t); else { t.GoalId = null; t.MilestoneId = null; }
        db.Goals.Remove(g);
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<bool> AddMilestoneAsync(int goalId, MilestoneForm f)
    {
        if (!await db.Goals.AnyAsync(g => g.Id == goalId)) return false;
        var order = await db.Milestones.Where(m => m.GoalId == goalId).MaxAsync(m => (int?)m.SortOrder) ?? 0;
        db.Milestones.Add(new() { GoalId = goalId, Title = f.Title.Trim(), DueDate = f.DueDate, SortOrder = order + 1 });
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<int?> UpdateMilestoneAsync(int id, MilestoneForm f)
    {
        var m = await db.Milestones.FirstOrDefaultAsync(m => m.Id == id);
        if (m is null) return null;
        m.Title = f.Title.Trim(); m.DueDate = f.DueDate;
        await db.SaveChangesAsync();
        return m.GoalId;
    }

    public async Task<int?> ToggleMilestoneAsync(int id)
    {
        var m = await db.Milestones.Include(m => m.Tasks).FirstOrDefaultAsync(m => m.Id == id);
        if (m is null) return null;
        if (m.Tasks.Count > 0) throw new RuleException("This milestone is completed through its tasks.");
        m.IsCompleted = !m.IsCompleted;
        await db.SaveChangesAsync();
        return m.GoalId;
    }

    public async Task<int?> DeleteMilestoneAsync(int id)
    {
        var m = await db.Milestones.Include(m => m.Tasks).FirstOrDefaultAsync(m => m.Id == id);
        if (m is null) return null;
        foreach (var t in m.Tasks.ToList()) t.MilestoneId = null;
        db.Milestones.Remove(m);
        await db.SaveChangesAsync();
        return m.GoalId;
    }
}
