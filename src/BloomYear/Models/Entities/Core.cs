using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;

namespace BloomYear.Models.Entities;

/// <summary>Every personal record implements this. BloomDbContext filters and guards on it.</summary>
public interface IOwned { string UserId { get; set; } }

public abstract class OwnedEntity : IOwned
{
    public int Id { get; set; }
    [MaxLength(450)] public string UserId { get; set; } = "";
    /// <summary>UTC. Set by BloomDbContext.</summary>
    public DateTime CreatedAt { get; set; }
    /// <summary>UTC. Set by BloomDbContext.</summary>
    public DateTime UpdatedAt { get; set; }
}

public class ApplicationUser : IdentityUser
{
    [MaxLength(80)] public string DisplayName { get; set; } = "";
    [MaxLength(80)] public string TimeZoneId { get; set; } = "UTC";
    [MaxLength(3)] public string Currency { get; set; } = "EUR";
    /// <summary>True only for the seeded demonstration account, whose data is labelled as sample data.</summary>
    public bool IsDemo { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class YearPlan : OwnedEntity
{
    public int Year { get; set; }
    [MaxLength(120)] public string? Theme { get; set; }
    [MaxLength(2000)] public string? Vision { get; set; }
    public List<MonthlyPlan> Months { get; set; } = [];
    public List<Goal> Goals { get; set; } = [];
}

public class MonthlyPlan : OwnedEntity
{
    public int YearPlanId { get; set; }
    public YearPlan YearPlan { get; set; } = null!;
    public int Month { get; set; }
    [MaxLength(160)] public string? Focus { get; set; }
    [MaxLength(2000)] public string? Priorities { get; set; }
}

public class Goal : OwnedEntity
{
    public int? YearPlanId { get; set; }
    public YearPlan? YearPlan { get; set; }
    [MaxLength(160)] public string Title { get; set; } = "";
    [MaxLength(2000)] public string? Description { get; set; }
    public LifeCategory Category { get; set; }
    public Priority Priority { get; set; } = Priority.Medium;
    public DateOnly StartDate { get; set; }
    public DateOnly TargetDate { get; set; }
    [MaxLength(300)] public string? ExpectedResult { get; set; }
    public decimal WeeklyHours { get; set; }
    public GoalStatus Status { get; set; } = GoalStatus.Active;
    public ProgressMode ProgressMode { get; set; }
    public decimal? TargetValue { get; set; }
    public decimal? CurrentValue { get; set; }
    [MaxLength(30)] public string? Unit { get; set; }
    public DateOnly? CompletedOn { get; set; }
    public List<GoalMilestone> Milestones { get; set; } = [];
    public List<TaskItem> Tasks { get; set; } = [];
}

public class GoalMilestone : OwnedEntity
{
    public int GoalId { get; set; }
    public Goal Goal { get; set; } = null!;
    [MaxLength(160)] public string Title { get; set; } = "";
    public DateOnly? DueDate { get; set; }
    /// <summary>Only meaningful for a milestone without tasks; otherwise its tasks decide.</summary>
    public bool IsCompleted { get; set; }
    public int SortOrder { get; set; }
    public List<TaskItem> Tasks { get; set; } = [];
    public bool IsDone => Tasks.Count > 0 ? Tasks.All(t => t.Status == TaskState.Completed) : IsCompleted;
}

public class TaskItem : OwnedEntity
{
    public int? GoalId { get; set; }
    public Goal? Goal { get; set; }
    public int? MilestoneId { get; set; }
    public GoalMilestone? Milestone { get; set; }
    [MaxLength(160)] public string Title { get; set; } = "";
    [MaxLength(2000)] public string? Description { get; set; }
    public LifeCategory Category { get; set; } = LifeCategory.Other;
    public Priority Priority { get; set; } = Priority.Medium;
    public DateOnly? DueDate { get; set; }
    public int EstimatedMinutes { get; set; } = 30;
    public int? ActualMinutes { get; set; }
    public TaskState Status { get; set; }
    public DateTime? CompletedAt { get; set; }
    /// <summary>The user's local calendar date of completion; statistics group on this.</summary>
    public DateOnly? CompletedOn { get; set; }
    public List<ScheduledBlock> Blocks { get; set; } = [];
}

/// <summary>Title is copied so history survives the deletion of the task.</summary>
public class TaskHistory : OwnedEntity
{
    public int? TaskItemId { get; set; }
    public TaskItem? TaskItem { get; set; }
    [MaxLength(160)] public string TaskTitle { get; set; } = "";
    public TaskAction Action { get; set; }
    public DateOnly? OldDueDate { get; set; }
    public DateOnly? NewDueDate { get; set; }
    [MaxLength(200)] public string? Detail { get; set; }
    /// <summary>User-local date of the change.</summary>
    public DateOnly OccurredOn { get; set; }
}

/// <summary>A weekly recurring window in which the user can work on tasks.</summary>
public class AvailabilitySlot : OwnedEntity
{
    public DayOfWeek Day { get; set; }
    public TimeOnly Start { get; set; }
    public TimeOnly End { get; set; }
}

/// <summary>A task placed in a concrete time slot. Local wall-clock time.</summary>
public class ScheduledBlock : OwnedEntity
{
    public int TaskItemId { get; set; }
    public TaskItem TaskItem { get; set; } = null!;
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public int Minutes => (int)(End - Start).TotalMinutes;
}

/// <summary>A proposal by the planner. Nothing changes in the schedule until it is accepted.</summary>
public class PlanSuggestion : OwnedEntity
{
    public int TaskItemId { get; set; }
    public TaskItem TaskItem { get; set; } = null!;
    public SuggestionKind Kind { get; set; }
    public SuggestionStatus Status { get; set; }
    public DateTime? Start { get; set; }
    public DateTime? End { get; set; }
    public DateOnly? NewDueDate { get; set; }
    [MaxLength(300)] public string Reason { get; set; } = "";
    /// <summary>Monday of the week the suggestion was made for.</summary>
    public DateOnly WeekStart { get; set; }
}

public class CalendarEvent : OwnedEntity
{
    [MaxLength(160)] public string Title { get; set; } = "";
    [MaxLength(2000)] public string? Description { get; set; }
    [MaxLength(160)] public string? Location { get; set; }
    public LifeCategory Category { get; set; } = LifeCategory.Other;
    /// <summary>Local wall-clock time.</summary>
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public bool IsAllDay { get; set; }
    public bool IsImportant { get; set; }
    public int? ReminderMinutesBefore { get; set; }
    public List<Reminder> Reminders { get; set; } = [];
}

public class Reminder : OwnedEntity
{
    public int? CalendarEventId { get; set; }
    public CalendarEvent? CalendarEvent { get; set; }
    [MaxLength(160)] public string Title { get; set; } = "";
    /// <summary>Local wall-clock time.</summary>
    public DateTime RemindAt { get; set; }
    public bool IsDelivered { get; set; }
}

public class Notification : OwnedEntity
{
    public NotificationType Type { get; set; }
    [MaxLength(200)] public string Title { get; set; } = "";
    [MaxLength(500)] public string Message { get; set; } = "";
    [MaxLength(200)] public string? Link { get; set; }
    /// <summary>Unique per user: the database itself refuses a duplicate.</summary>
    [MaxLength(120)] public string DedupKey { get; set; } = "";
    public bool IsRead { get; set; }
    /// <summary>Deleted by the user. The row stays so that the same notice is not generated again.</summary>
    public bool IsDismissed { get; set; }
}

public class NotificationPreference : OwnedEntity
{
    public bool TaskDue { get; set; } = true;
    public bool TaskOverdue { get; set; } = true;
    public bool Events { get; set; } = true;
    public bool GoalDue { get; set; } = true;
    public bool WeeklyReview { get; set; } = true;
    public bool MonthlyReview { get; set; } = true;
    public int TaskLeadDays { get; set; } = 1;
    public int GoalLeadDays { get; set; } = 7;
    public TimeOnly DailyTime { get; set; } = new(8, 0);
    public DayOfWeek WeeklyReviewDay { get; set; } = DayOfWeek.Sunday;
    public TimeOnly ReviewTime { get; set; } = new(18, 0);
    public bool EmailEnabled { get; set; }
}

public class ChatMessage : OwnedEntity
{
    public bool FromUser { get; set; }
    [MaxLength(4000)] public string Text { get; set; } = "";
    /// <summary>State of the guided conversation after this message (assistant messages only).</summary>
    public string? StateJson { get; set; }
    public string? ProposalJson { get; set; }
    public ProposalStatus ProposalStatus { get; set; }
    public int? CreatedGoalId { get; set; }
}
