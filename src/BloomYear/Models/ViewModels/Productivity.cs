using System.ComponentModel.DataAnnotations;
using BloomYear.Models.Entities;

namespace BloomYear.Models.ViewModels;

public record Option(int Id, string Text, int? ParentId = null);

/// <summary>What the views see of a task. Entities stay inside the services.</summary>
public record TaskRow(int Id, string Title, string? Description, int? GoalId, string? GoalTitle, int? MilestoneId, string? MilestoneTitle, LifeCategory Category,
    Priority Priority, TaskState Status, DateOnly? DueDate, int EstimatedMinutes, int? ActualMinutes, DateOnly? CompletedOn)
{
    public bool IsDone => Status == TaskState.Completed;
    public static TaskRow From(TaskItem t) => new(t.Id, t.Title, t.Description, t.GoalId, t.Goal?.Title, t.MilestoneId, t.Milestone?.Title, t.Category, t.Priority, t.Status,
        t.DueDate, t.EstimatedMinutes, t.ActualMinutes, t.CompletedOn);
}
public record HistoryRow(int? TaskId, string Title, TaskAction Action, DateOnly? OldDueDate, DateOnly? NewDueDate, string? Detail, DateOnly OccurredOn)
{ public static HistoryRow From(TaskHistory h) => new(h.TaskItemId, h.TaskTitle, h.Action, h.OldDueDate, h.NewDueDate, h.Detail, h.OccurredOn); }
public record BlockRow(int Id, int TaskId, string Title, DateTime Start, DateTime End, bool IsDone)
{ public static BlockRow From(ScheduledBlock b) => new(b.Id, b.TaskItemId, b.TaskItem.Title, b.Start, b.End, b.TaskItem.Status == TaskState.Completed); }
public record EventRow(int Id, string Title, string? Location, DateTime Start, DateTime End, bool IsAllDay, bool IsImportant)
{ public static EventRow From(CalendarEvent e) => new(e.Id, e.Title, e.Location, e.Start, e.End, e.IsAllDay, e.IsImportant); }
public record SuggestionRow(int Id, int TaskId, string Title, DateTime Start, DateTime End, DateOnly? NewDueDate, string Reason);
public record MilestoneRow(int Id, string Title, DateOnly? DueDate, bool IsDone, List<TaskRow> Tasks);
public record TaskDetailsVm(TaskRow Task, List<BlockRow> Blocks, List<HistoryRow> History, DateOnly Today, DateTime Now);

public class GoalForm : IValidatableObject
{
    [Required, StringLength(160, MinimumLength = 3)] public string Title { get; set; } = "";
    [StringLength(2000)] public string? Description { get; set; }
    public LifeCategory Category { get; set; }
    public Priority Priority { get; set; } = Priority.Medium;
    [Display(Name = "Start date")] public DateOnly StartDate { get; set; }
    [Display(Name = "Target date")] public DateOnly TargetDate { get; set; }
    [Display(Name = "Expected result"), StringLength(300)] public string? ExpectedResult { get; set; }
    [Display(Name = "Hours per week"), Range(0, 80)] public decimal WeeklyHours { get; set; }
    [Display(Name = "Save as draft")] public bool IsDraft { get; set; }
    [Display(Name = "How progress is measured")] public ProgressMode ProgressMode { get; set; }
    [Display(Name = "Target number"), Range(0.01, 999999999)] public decimal? TargetValue { get; set; }
    [Display(Name = "Current number"), Range(0, 999999999)] public decimal? CurrentValue { get; set; }
    [StringLength(30)] public string? Unit { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext c)
    {
        if (TargetDate < StartDate) yield return new("The target date must be on or after the start date.", [nameof(TargetDate)]);
        if (ProgressMode == ProgressMode.Measured && TargetValue is null) yield return new("Enter the number you want to reach.", [nameof(TargetValue)]);
    }
}
public class MilestoneForm
{
    [Required, StringLength(160, MinimumLength = 2)] public string Title { get; set; } = "";
    [Display(Name = "Due date")] public DateOnly? DueDate { get; set; }
}
public record GoalCardVm(int Id, string Title, LifeCategory Category, Priority Priority, GoalStatus Status, DateOnly TargetDate, int Progress, int DoneSteps, int TotalSteps, string? ExpectedResult, bool IsLate);
public record GoalListVm(List<GoalCardVm> Goals, GoalStatus? Status, LifeCategory? Category, Dictionary<GoalStatus, int> Counts);
public record GoalDetailsVm(GoalForm Goal, GoalCardVm Card, IReadOnlyList<GoalStatus> NextStatuses, List<MilestoneRow> Milestones, List<TaskRow> LooseTasks, DateOnly Today, int PlannedMinutes);

public class TaskForm
{
    [Required, StringLength(160, MinimumLength = 2)] public string Title { get; set; } = "";
    [StringLength(2000)] public string? Description { get; set; }
    [Display(Name = "Goal")] public int? GoalId { get; set; }
    [Display(Name = "Milestone")] public int? MilestoneId { get; set; }
    public LifeCategory Category { get; set; } = LifeCategory.Other;
    public Priority Priority { get; set; } = Priority.Medium;
    [Display(Name = "Due date")] public DateOnly? DueDate { get; set; }
    [Display(Name = "Estimated minutes"), Range(5, 6000)] public int EstimatedMinutes { get; set; } = 30;
    [Display(Name = "Actual minutes"), Range(0, 6000)] public int? ActualMinutes { get; set; }
    public TaskState Status { get; set; }
}
public enum TaskSort { Due, Priority, Newest, Title }
public class TaskFilter
{
    /// <summary>today, week, overdue, all, or empty for all open tasks.</summary>
    public string? View { get; set; }
    public string? Q { get; set; }
    public Priority? Priority { get; set; }
    public TaskState? Status { get; set; }
    public DateOnly? Date { get; set; }
    public int? GoalId { get; set; }
    public TaskSort Sort { get; set; }
    public int Page { get; set; } = 1;
}
public record TaskListVm(TaskFilter Filter, List<TaskRow> Tasks, int Total, int Pages, int TodayCount, int WeekCount, int OverdueCount, int OpenCount, DateOnly Today, List<Option> Goals);

public record DayPlan(DateOnly Date, List<BlockRow> Blocks, List<EventRow> Events, List<TaskRow> DueUnplanned, int AvailableMinutes, int PlannedMinutes, List<TimeRangeVm> Free, bool IsPast)
{ public bool IsOverloaded => PlannedMinutes > AvailableMinutes; }
public record TimeRangeVm(DateTime Start, DateTime End);
public record WeekPlanVm(DateOnly WeekStart, DateOnly Today, List<DayPlan> Days, List<SuggestionRow> Suggestions, List<TaskRow> Unplanned, Dictionary<int, int> UnplannedMinutes, bool HasAvailability, int AvailableMinutes, int DemandMinutes);
public class BlockForm
{
    public int TaskId { get; set; }
    public DateOnly Date { get; set; }
    public TimeOnly Start { get; set; }
    [Range(5, 720)] public int Minutes { get; set; } = 60;
}
public class AvailabilityForm { public List<AvailabilityRow> Rows { get; set; } = []; }
public class AvailabilityRow { public DayOfWeek Day { get; set; } public TimeOnly? Start { get; set; } public TimeOnly? End { get; set; } }

public record Finding(string Severity, string Title, string Detail);
public record RealityCheckVm(DateOnly WeekStart, DateOnly Today, bool HasAvailability, int WeeklyMinutes, int AvailableMinutes, int DemandMinutes,
    List<DayPlan> Days, List<Finding> Findings, List<Services.Move> Moves, string Verdict)
{ public int Excess => DemandMinutes - AvailableMinutes; }

public class EventForm : IValidatableObject
{
    [Required, StringLength(160, MinimumLength = 2)] public string Title { get; set; } = "";
    [StringLength(2000)] public string? Description { get; set; }
    [StringLength(160)] public string? Location { get; set; }
    public LifeCategory Category { get; set; } = LifeCategory.Other;
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public bool IsAllDay { get; set; }
    public bool IsImportant { get; set; }
    [Range(0, 20160)] public int? ReminderMinutesBefore { get; set; }
    public IEnumerable<ValidationResult> Validate(ValidationContext c)
    { if (End <= Start) yield return new("The end must be after the start.", [nameof(End)]); }
}
public class MoveForm { public DateTime Start { get; set; } public DateTime? End { get; set; } public bool AllDay { get; set; } }
public class ReminderForm
{
    [Required, StringLength(160, MinimumLength = 2)] public string Title { get; set; } = "";
    public DateTime RemindAt { get; set; }
}
