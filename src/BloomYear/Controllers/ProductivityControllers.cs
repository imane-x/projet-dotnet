using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Models.ViewModels;
using BloomYear.Services;
using Microsoft.AspNetCore.Mvc;

namespace BloomYear.Controllers;

public class DashboardController(DashboardService dashboard) : BloomController
{
    public async Task<IActionResult> Index(DateOnly? date) => View(await dashboard.BuildAsync(date));
}

public class YearController(YearPlanService plans, CurrentUser user) : BloomController
{
    [HttpGet]
    public async Task<IActionResult> Index(int? year) => year is < 2000 or > 2100 ? NotFound() : View(await plans.GetAsync(year ?? user.Today.Year));
    [HttpPost]
    public async Task<IActionResult> Index([FromForm(Name = "Year")] int year, [Bind(Prefix = "Form")] YearPlanForm form)
    {
        if (year is < 2000 or > 2100) return NotFound();
        RequireValid();
        await plans.SaveAsync(year, form);
        Success("Year plan saved.");
        return RedirectToAction(nameof(Index), new { year });
    }
}

public class GoalsController(GoalService goals, CurrentUser user) : BloomController
{
    public async Task<IActionResult> Index(GoalStatus? status, LifeCategory? category) => View(await goals.ListAsync(status, category));
    public async Task<IActionResult> Details(int id) => await goals.DetailsAsync(id) is { } vm ? View(vm) : NotFound();

    [HttpGet] public IActionResult Create() => View("Edit", new GoalForm { StartDate = user.Today, TargetDate = user.Today.AddMonths(3), WeeklyHours = 2 });
    [HttpPost]
    public async Task<IActionResult> Create(GoalForm f)
    {
        var id = 0;
        if (!await TryAsync(async () => id = await goals.CreateAsync(f))) return View("Edit", f);
        Success("Goal created. Add milestones or tasks to follow its progress.");
        return RedirectToAction(nameof(Details), new { id });
    }
    [HttpGet] public async Task<IActionResult> Edit(int id) => await goals.FormAsync(id) is { } f ? View(f) : NotFound();
    [HttpPost]
    public async Task<IActionResult> Edit(int id, GoalForm f)
    {
        var found = true;
        if (!await TryAsync(async () => found = await goals.UpdateAsync(id, f))) return View(f);
        if (!found) return NotFound();
        Success("Goal saved.");
        return RedirectToAction(nameof(Details), new { id });
    }
    [HttpPost] public async Task<IActionResult> Status(int id, GoalStatus status) => Done(await goals.SetStatusAsync(id, status), $"Goal is now {status.Label().ToLower()}.", $"/Goals/Details/{id}");
    [HttpPost] public async Task<IActionResult> Value(int id, decimal value) { RequireValid(); return Done(await goals.SetValueAsync(id, value), "Progress updated.", $"/Goals/Details/{id}"); }
    [HttpPost]
    public async Task<IActionResult> Delete(int id, bool withTasks)
    {
        if (!await goals.DeleteAsync(id, withTasks)) return NotFound();
        Success(withTasks ? "Goal and its tasks deleted." : "Goal deleted. Its tasks were kept.");
        return RedirectToAction(nameof(Index));
    }
    [HttpPost] public async Task<IActionResult> AddMilestone(int id, MilestoneForm f) { RequireValid(); return Done(await goals.AddMilestoneAsync(id, f), "Milestone added.", $"/Goals/Details/{id}"); }
    [HttpPost] public async Task<IActionResult> EditMilestone(int id, MilestoneForm f) { RequireValid(); return Done(await goals.UpdateMilestoneAsync(id, f) != null, "Milestone saved.", "/Goals"); }
    [HttpPost] public async Task<IActionResult> ToggleMilestone(int id) => await goals.ToggleMilestoneAsync(id) != null ? Back("/Goals") : NotFound();
    [HttpPost] public async Task<IActionResult> DeleteMilestone(int id) => Done(await goals.DeleteMilestoneAsync(id) != null, "Milestone deleted. Its tasks were kept.", "/Goals");
}

public class TasksController(TaskService tasks, GoalService goals, CurrentUser user) : BloomController
{
    public async Task<IActionResult> Index(TaskFilter f) { ModelState.Clear(); return View(await tasks.ListAsync(f)); }
    public async Task<IActionResult> Details(int id) => await tasks.DetailsAsync(id) is { } vm ? View(vm) : NotFound();
    public async Task<IActionResult> History(TaskAction? filter) { ViewBag.Filter = filter; return View(await tasks.RecentHistoryAsync(filter)); }

    private async Task<IActionResult> FormAsync(TaskForm f)
    {
        ViewBag.Goals = await goals.OptionsAsync(f.GoalId);
        ViewBag.Milestones = await goals.MilestoneOptionsAsync();
        return View("Edit", f);
    }
    [HttpGet] public Task<IActionResult> Create(int? goalId, int? milestoneId, DateOnly? date) => FormAsync(new() { GoalId = goalId, MilestoneId = milestoneId, DueDate = date ?? user.Today });
    [HttpPost]
    public async Task<IActionResult> Create(TaskForm f, bool another)
    {
        if (!await TryAsync(() => tasks.CreateAsync(f))) return await FormAsync(f);
        Success($"\"{f.Title.Trim()}\" added.");
        if (another) return RedirectToAction(nameof(Create), new { f.GoalId, f.MilestoneId, date = f.DueDate?.ToString("yyyy-MM-dd") });
        return f.GoalId is { } g ? RedirectToAction("Details", "Goals", new { id = g }) : RedirectToAction(nameof(Index));
    }
    /// <summary>One-line entry from the dashboard and the task list.</summary>
    [HttpPost]
    public async Task<IActionResult> Quick(string? title, DateOnly? dueDate, int minutes = 30)
    {
        if (title?.Trim().Length is not (>= 2 and <= 160)) throw new RuleException("Give the task a title of 2 to 160 characters.");
        await tasks.CreateAsync(new() { Title = title, DueDate = dueDate, EstimatedMinutes = Math.Clamp(minutes, 5, 6000) });
        Success("Task added.");
        return Back("/Tasks");
    }
    [HttpGet] public async Task<IActionResult> Edit(int id) => await tasks.FormAsync(id) is { } f ? await FormAsync(f) : NotFound();
    [HttpPost]
    public async Task<IActionResult> Edit(int id, TaskForm f)
    {
        var found = true;
        if (!await TryAsync(async () => found = await tasks.UpdateAsync(id, f))) return await FormAsync(f);
        if (!found) return NotFound();
        Success("Task saved.");
        return RedirectToAction(nameof(Details), new { id });
    }
    [HttpPost]
    public async Task<IActionResult> Status(int id, TaskState status) => Done(await tasks.SetStatusAsync(id, status), status == TaskState.Completed ? "Task completed." : $"Task moved to {status.Label().ToLower()}.", "/Tasks");
    [HttpPost]
    public async Task<IActionResult> Reschedule(int id, DateOnly? date)
    {
        if (date is not { } d) throw new RuleException("Choose a date.");
        return Done(await tasks.RescheduleAsync(id, d), $"Task moved to {Fmt.Day(d)}.", "/Tasks");
    }
    [HttpPost]
    public async Task<IActionResult> Delete(int id)
    {
        if (!await tasks.DeleteAsync(id)) return NotFound();
        Success("Task deleted.");
        return RuleExceptionFilter.BackUrl(Request) is { } b && !b.Contains($"/{id}") ? LocalRedirect(b) : RedirectToAction(nameof(Index));
    }
}

public class PlannerController(PlanningService planning, CurrentUser user) : BloomController
{
    public async Task<IActionResult> Index(DateOnly? week) => View(await planning.WeekAsync(week ?? user.Today));
    public async Task<IActionResult> Day(DateOnly? date)
    {
        var d = date ?? user.Today;
        ViewBag.Date = d;
        return View(await planning.WeekAsync(d));
    }

    [HttpGet] public async Task<IActionResult> Availability() => View(await planning.AvailabilityAsync());
    [HttpPost]
    public async Task<IActionResult> Availability(AvailabilityForm f)
    {
        if (!await TryAsync(() => planning.SaveAvailabilityAsync(f))) return View(f);
        Success("Availability saved.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Suggest(DateOnly week)
    {
        var (n, unplaced) = await planning.SuggestAsync(week);
        Success(n == 0 && unplaced.Count == 0 ? "Everything due soon already has a time slot." : $"{Fmt.Plural(n, "time slot")} proposed. Nothing changes until you accept." +
            (unplaced.Count > 0 ? $" No time was found for: {string.Join(", ", unplaced.Take(5).Select(u => u.Title))}." : ""));
        return RedirectToAction(nameof(Index), new { week = week.ToString("yyyy-MM-dd") });
    }
    [HttpPost]
    public async Task<IActionResult> Accept(int id, DateTime? start, int? minutes)
    {
        if (minutes is < 5 or > 720) throw new RuleException("Choose a length between 5 minutes and 12 hours.");
        return Done(await planning.AcceptAsync(id, start, minutes), "Time slot added to your schedule.", "/Planner");
    }
    [HttpPost] public async Task<IActionResult> Reject(int id) => Done(await planning.RejectAsync(id), "Proposal rejected.", "/Planner");
    [HttpPost]
    public async Task<IActionResult> AcceptAll(DateOnly week)
    {
        var (ok, skipped) = await planning.AcceptAllAsync(week);
        Success($"{Fmt.Plural(ok, "time slot")} added." + (skipped > 0 ? $" {Fmt.Plural(skipped, "proposal")} no longer fitted and stayed open." : ""));
        return Back("/Planner");
    }
    [HttpPost] public async Task<IActionResult> RejectAll(DateOnly week) { await planning.RejectAllAsync(week); Success("All proposals rejected."); return Back("/Planner"); }

    [HttpPost]
    public async Task<IActionResult> AddBlock(BlockForm f)
    {
        RequireValid();
        var start = f.Date.At(f.Start);
        await planning.AddBlockAsync(f.TaskId, start, start.AddMinutes(f.Minutes));
        Success("Time slot added.");
        return Back("/Planner");
    }
    [HttpPost]
    public async Task<IActionResult> MoveBlock(int id, BlockForm f)
    {
        RequireValid();
        var start = f.Date.At(f.Start);
        return Done(await planning.MoveBlockAsync(id, start, start.AddMinutes(f.Minutes)), "Time slot moved.", "/Planner");
    }
    [HttpPost] public async Task<IActionResult> RemoveBlock(int id) => Done(await planning.RemoveBlockAsync(id), "Time slot removed. The task is still on your list.", "/Planner");

    public async Task<IActionResult> RealityCheck(DateOnly? week) => View(await planning.RealityCheckAsync(week ?? user.Today));
    [HttpPost]
    public async Task<IActionResult> DecideMove(int taskId, DateOnly week, DateOnly newDate, bool accept) =>
        Done(await planning.DecideMoveAsync(taskId, week, newDate, accept), accept ? $"Task moved to {Fmt.Day(newDate)}." : "Recommendation rejected. The task keeps its date.", "/Planner/RealityCheck");
}

public class CalendarController(CalendarService calendar, CurrentUser user) : BloomController
{
    public IActionResult Index(DateOnly? date) => View(date ?? user.Today);

    /// <summary>FullCalendar feed. <paramref name="to"/> is exclusive.</summary>
    public async Task<IActionResult> Feed(DateOnly from, DateOnly to, string? kinds)
    {
        if (!ModelState.IsValid || to < from) return BadRequest();
        return Json(await calendar.FeedAsync(from, to, (kinds ?? "").Split(',').ToHashSet()));
    }
    public async Task<IActionResult> Event(int id) => await calendar.FindAsync(id) is { } e ? Json(e) : NotFound();
    [HttpPost]
    public async Task<IActionResult> Save(int? id, EventForm f)
    {
        RequireValid();
        return await calendar.SaveEventAsync(id is 0 ? null : id, f) is > 0 and var saved ? Json(new { id = saved, message = "Event saved." }) : NotFound();
    }
    [HttpPost] public async Task<IActionResult> Delete(int id) => await calendar.DeleteEventAsync(id) ? Json(new { message = "Event deleted." }) : NotFound();
    [HttpPost] public async Task<IActionResult> Move(int id, string kind, MoveForm f) { RequireValid(); return await calendar.MoveAsync(kind, id, f) ? Json(new { message = "Moved." }) : NotFound(); }
    [HttpPost] public async Task<IActionResult> Reminder(ReminderForm f) { RequireValid(); return Json(new { id = await calendar.AddReminderAsync(f), message = "Reminder saved." }); }
    [HttpPost] public async Task<IActionResult> DeleteReminder(int id) => await calendar.DeleteReminderAsync(id) ? Json(new { message = "Reminder deleted." }) : NotFound();
}
