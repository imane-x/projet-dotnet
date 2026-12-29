using System.ComponentModel.DataAnnotations;
using BloomYear.Models.Entities;

namespace BloomYear.Models.ViewModels;

/// <summary>Data for the shared chart partial, which also renders it as a table.</summary>
public record ChartVm(string Title, string Type, List<string> Labels, List<ChartSeries> Series, string Unit = "", int Height = 220, int? Max = null);
public record ChartSeries(string Name, List<decimal> Values);

// Year plan
public class YearPlanForm
{
    public int Year { get; set; }
    [StringLength(120)] public string? Theme { get; set; }
    [StringLength(2000)] public string? Vision { get; set; }
    public List<MonthForm> Months { get; set; } = [];
}
public class MonthForm
{
    [Range(1, 12)] public int Month { get; set; }
    [StringLength(160)] public string? Focus { get; set; }
    [StringLength(2000)] public string? Priorities { get; set; }
}
public record YearPlanVm(YearPlanForm Form, ILookup<int, GoalCardVm> GoalsByMonth, List<Petal> Petals, DateOnly Today);
/// <summary>Tasks due in a month and how many of them are completed.</summary>
public record Petal(int Month, int Done, int Total) { public int Percent => Total == 0 ? 0 : 100 * Done / Total; }

// Habits
public class HabitForm : IValidatableObject
{
    [Required, StringLength(120, MinimumLength = 2)] public string Name { get; set; } = "";
    [StringLength(500)] public string? Description { get; set; }
    public LifeCategory Category { get; set; } = LifeCategory.Health;
    public HabitFrequency Frequency { get; set; }
    [Display(Name = "Times per week"), Range(1, 7)] public int TimesPerWeek { get; set; } = 3;
    public List<DayOfWeek> Days { get; set; } = [];
    [Display(Name = "Start date")] public DateOnly StartDate { get; set; }
    public IEnumerable<ValidationResult> Validate(ValidationContext c)
    { if (Frequency == HabitFrequency.Custom && Days.Count == 0) yield return new("Choose at least one day.", [nameof(Days)]); }
}
public enum HabitDayState { Done, Planned, Optional, Paused, Unavailable }
public record HabitDay(DateOnly Date, HabitDayState State, bool CanToggle);
public record HabitRow(int Id, string Name, string FrequencyText, bool IsPaused, List<HabitDay> Days, int WeekDone, int WeekGoal, int MonthPercent, bool HasMonthData);
public record HabitWeekVm(DateOnly WeekStart, DateOnly Today, List<HabitRow> Active, List<HabitRow> Paused);
public record HabitDetailsVm(HabitRow Row, string? Description, DateOnly StartDate, DateOnly Month, List<HabitDay> Calendar, int MonthDone, int MonthExpected, int TotalCheckIns,
    int BestRunWeeks, ChartVm Consistency, List<DateOnly> Recent, DateOnly Today);

// Finance
public class IncomeForm
{
    [Required, StringLength(120, MinimumLength = 2)] public string Source { get; set; } = "";
    [Range(0.01, 999999999)] public decimal Amount { get; set; }
    public DateOnly Date { get; set; }
    [StringLength(300)] public string? Note { get; set; }
}
public class ExpenseForm
{
    [Required, StringLength(120, MinimumLength = 2)] public string Label { get; set; } = "";
    [Display(Name = "Category")] public int ExpenseCategoryId { get; set; }
    [Range(0.01, 999999999)] public decimal Amount { get; set; }
    public DateOnly Date { get; set; }
    [StringLength(300)] public string? Note { get; set; }
}
public class SavingsForm
{
    [Required, StringLength(120, MinimumLength = 2)] public string Name { get; set; } = "";
    [Display(Name = "Target amount"), Range(0.01, 999999999)] public decimal TargetAmount { get; set; }
    [Display(Name = "Target date")] public DateOnly? TargetDate { get; set; }
}
public record MoneyEntry(bool IsIncome, int Id, string Label, string? Category, decimal Amount, DateOnly Date, string? Note);
public record CategoryRow(int Id, string Name, decimal Spent, decimal? Budget)
{
    public decimal? Left => Budget - Spent;
    public int Percent => Budget is > 0 ? (int)Math.Round(100 * Spent / Budget.Value) : 0;
}
public record SavingsRow(int Id, string Name, decimal Target, decimal Saved, DateOnly? TargetDate, decimal? PerMonth)
{ public int Percent => (int)Math.Clamp(Math.Floor(100 * Saved / Target), 0, 100); }
public record FinanceVm(DateOnly Month, DateOnly Today, string Currency, decimal Income, decimal Expenses, decimal Budgeted, decimal SpentInBudget,
    List<MoneyEntry> Entries, List<CategoryRow> Categories, List<SavingsRow> Savings, ChartVm Trend, ChartVm ByCategory, bool CanCopyBudget)
{
    public decimal Balance => Income - Expenses;
    public decimal RemainingBudget => Budgeted - SpentInBudget;
}

// Reviews
public class WeeklyReviewForm
{
    [StringLength(4000)] public string? Achievements { get; set; }
    [StringLength(4000)] public string? Difficulties { get; set; }
    [Display(Name = "Next week's priorities"), StringLength(4000)] public string? NextPriorities { get; set; }
}
public class MonthlyReviewForm
{
    [Display(Name = "Monthly achievements"), StringLength(4000)] public string? Achievements { get; set; }
    [Display(Name = "Unfinished objectives"), StringLength(4000)] public string? UnfinishedObjectives { get; set; }
    [Display(Name = "Lessons learned"), StringLength(4000)] public string? LessonsLearned { get; set; }
    [Display(Name = "Personal notes"), StringLength(4000)] public string? Notes { get; set; }
    [Display(Name = "Next month's priorities"), StringLength(4000)] public string? NextPriorities { get; set; }
}
/// <summary>What the database says about a period.</summary>
public record PeriodFacts(DateOnly From, DateOnly To, List<TaskRow> Completed, List<string> Postponed, int MinutesDone, int DueDone, int DueTotal, List<GoalCardVm> Goals,
    List<string> GoalsCompleted, List<TaskRow> Unfinished)
{ public int GoalsProgress => Goals.Count == 0 ? 0 : (int)Math.Round(Goals.Average(g => g.Progress)); }
public record WeeklyReviewVm(WeeklyReviewForm Form, PeriodFacts Facts, string? PreviousPriorities, bool IsSaved, DateOnly Today);
public record MonthlyReviewVm(MonthlyReviewForm Form, PeriodFacts Facts, string? PreviousPriorities, bool IsSaved, DateOnly Today);
public record ReviewIndexVm(DateOnly Today, List<WeeklyRow> Weekly, List<MonthlyRow> Monthly, bool ThisWeekSaved, bool ThisMonthSaved);
public record WeeklyRow(DateOnly WeekStart, int TasksCompleted, int TasksPostponed, int GoalsProgress, string? Excerpt);
public record MonthlyRow(int Year, int Month, string? Excerpt);

// Dashboard and analytics
public record AgendaItem(DateTime When, bool AllDay, string Title, string Kind, string Link);
public record HabitTick(int Id, string Name, bool Done, string Detail);
public record DashboardVm(string Name, DateOnly Day, DateTime Now, List<TaskRow> Tasks, List<TaskRow> Overdue, List<BlockRow> Blocks, List<AgendaItem> Deadlines, List<AgendaItem> Agenda,
    List<GoalCardVm> Goals, int OverallProgress, int WeekDone, int WeekMinutes, int LastWeekDone, int MonthDone, int MonthTotal, List<HabitTick> Habits,
    List<Petal> Petals, List<string> Achievements, ChartVm Week, bool IsEmpty, bool HasAvailability, string? ReviewDue)
{ public DateOnly Today => DateOnly.FromDateTime(Now); }
public record AnalyticsVm(DateOnly From, DateOnly To, DateOnly Today, string Currency, int TotalGoals, int CompletedGoals, int ActiveGoals, int CompletedTasks, int MinutesDone,
    int DueDone, int DueTotal, int HabitDone, int HabitExpected, decimal Income, decimal Expenses, ChartVm Weekly, ChartVm Monthly, ChartVm Goals, ChartVm Habits, ChartVm Money, ChartVm Spending);

// Notifications and settings
public record NotificationRow(int Id, NotificationType Type, string Title, string Message, string? Link, bool IsRead, DateTime CreatedLocal);
public record NotificationListVm(List<NotificationRow> Items, int Unread, bool UnreadOnly);
public class PreferencesForm
{
    [Display(Name = "Upcoming tasks")] public bool TaskDue { get; set; }
    [Display(Name = "Overdue tasks")] public bool TaskOverdue { get; set; }
    [Display(Name = "Events and reminders")] public bool Events { get; set; }
    [Display(Name = "Goal deadlines")] public bool GoalDue { get; set; }
    [Display(Name = "Weekly review")] public bool WeeklyReview { get; set; }
    [Display(Name = "Monthly review")] public bool MonthlyReview { get; set; }
    [Display(Name = "Days before a task is due"), Range(0, 14)] public int TaskLeadDays { get; set; }
    [Display(Name = "Days before a goal is due"), Range(0, 60)] public int GoalLeadDays { get; set; }
    [Display(Name = "Time of the daily check")] public TimeOnly DailyTime { get; set; }
    [Display(Name = "Weekly review day")] public DayOfWeek WeeklyReviewDay { get; set; }
    [Display(Name = "Review reminder time")] public TimeOnly ReviewTime { get; set; }
    [Display(Name = "Also send by email")] public bool EmailEnabled { get; set; }
}
public class ProfileForm
{
    [Display(Name = "Your name"), Required, StringLength(80, MinimumLength = 2)] public string DisplayName { get; set; } = "";
    [Display(Name = "Time zone"), Required, StringLength(80)] public string TimeZoneId { get; set; } = "UTC";
    [Required, RegularExpression("^[A-Z]{3}$")] public string Currency { get; set; } = "EUR";
}
public class PasswordForm
{
    [Display(Name = "Current password"), Required, DataType(DataType.Password)] public string CurrentPassword { get; set; } = "";
    [Display(Name = "New password"), Required, StringLength(100, MinimumLength = 10), DataType(DataType.Password)] public string NewPassword { get; set; } = "";
    [Display(Name = "Repeat the new password"), Compare(nameof(NewPassword), ErrorMessage = "The two passwords do not match."), DataType(DataType.Password)] public string Confirm { get; set; } = "";
}
public record SettingsVm(ProfileForm Profile, PreferencesForm Preferences, string Email, bool IsDemo);

// Accounts
public class RegisterForm
{
    [Display(Name = "Your name"), Required, StringLength(80, MinimumLength = 2)] public string DisplayName { get; set; } = "";
    [Required, EmailAddress, StringLength(256)] public string Email { get; set; } = "";
    [Required, StringLength(100, MinimumLength = 10), DataType(DataType.Password)] public string Password { get; set; } = "";
    [Display(Name = "Repeat the password"), Compare(nameof(Password), ErrorMessage = "The two passwords do not match."), DataType(DataType.Password)] public string Confirm { get; set; } = "";
    /// <summary>Detected by the browser; falls back to UTC.</summary>
    [StringLength(80)] public string? TimeZoneId { get; set; }
}
public class LoginForm
{
    [Required, EmailAddress] public string Email { get; set; } = "";
    [Required, DataType(DataType.Password)] public string Password { get; set; } = "";
    [Display(Name = "Keep me signed in")] public bool Remember { get; set; }
    public string? ReturnUrl { get; set; }
}
public class EmailForm { [Required, EmailAddress] public string Email { get; set; } = ""; }
public class ResetForm
{
    [Required] public string UserId { get; set; } = "";
    [Required] public string Token { get; set; } = "";
    [Display(Name = "New password"), Required, StringLength(100, MinimumLength = 10), DataType(DataType.Password)] public string Password { get; set; } = "";
    [Display(Name = "Repeat the new password"), Compare(nameof(Password), ErrorMessage = "The two passwords do not match."), DataType(DataType.Password)] public string Confirm { get; set; } = "";
}

// Assistant
public class ProposalForm : IValidatableObject
{
    /// <summary>Set when the plan adds steps to an existing goal.</summary>
    public int? GoalId { get; set; }
    [Required, StringLength(160, MinimumLength = 3)] public string Title { get; set; } = "";
    [Display(Name = "Measurable result"), StringLength(300)] public string? ExpectedResult { get; set; }
    public LifeCategory Category { get; set; }
    [Display(Name = "Hours per week"), Range(0, 80)] public decimal WeeklyHours { get; set; }
    [Display(Name = "Start date")] public DateOnly StartDate { get; set; }
    [Display(Name = "Target date")] public DateOnly TargetDate { get; set; }
    [MaxLength(20)] public List<ProposedMilestone> Milestones { get; set; } = [];
    public IEnumerable<ValidationResult> Validate(ValidationContext c)
    {
        if (TargetDate < StartDate) yield return new("The target date must be on or after the start date.", [nameof(TargetDate)]);
        if (!Milestones.Any(m => m.Include)) yield return new("Keep at least one milestone, or reject the plan.", [nameof(Milestones)]);
    }
}
public class ProposedMilestone
{
    public bool Include { get; set; } = true;
    [Required, StringLength(160, MinimumLength = 2)] public string Title { get; set; } = "";
    public DateOnly DueDate { get; set; }
    [MaxLength(20)] public List<ProposedTask> Tasks { get; set; } = [];
}
public class ProposedTask
{
    public bool Include { get; set; } = true;
    [Required, StringLength(160, MinimumLength = 2)] public string Title { get; set; } = "";
    [Range(5, 6000)] public int Minutes { get; set; } = 60;
    public DateOnly DueDate { get; set; }
}
public record ChatRow(int Id, bool FromUser, string Text, ProposalForm? Proposal, ProposalStatus Status, int? CreatedGoalId, List<string> Choices);
public record AssistantVm(List<ChatRow> Messages, bool InConversation);

// Shared partials
public record TaskLine(TaskRow Task, DateOnly Today, bool ShowGoal = true);
public record BloomVm(List<Petal> Petals, int? CurrentMonth, string Center, string Caption, string Description);
