using System.ComponentModel.DataAnnotations;

namespace BloomYear.Models.Entities;

public class Habit : OwnedEntity
{
    [MaxLength(120)] public string Name { get; set; } = "";
    [MaxLength(500)] public string? Description { get; set; }
    public LifeCategory Category { get; set; } = LifeCategory.Health;
    public HabitFrequency Frequency { get; set; }
    /// <summary>Weekly frequency: how many days per week.</summary>
    public int TimesPerWeek { get; set; } = 1;
    /// <summary>Custom frequency: bit n is DayOfWeek n (Sunday = bit 0).</summary>
    public int DaysMask { get; set; }
    public DateOnly StartDate { get; set; }
    public bool IsPaused { get; set; }
    public List<HabitEntry> Entries { get; set; } = [];
    public List<HabitPause> Pauses { get; set; } = [];
}

public class HabitEntry : OwnedEntity
{
    public int HabitId { get; set; }
    public Habit Habit { get; set; } = null!;
    public DateOnly Date { get; set; }
}

/// <summary>Paused days are never counted as missed.</summary>
public class HabitPause : OwnedEntity
{
    public int HabitId { get; set; }
    public Habit Habit { get; set; } = null!;
    public DateOnly From { get; set; }
    /// <summary>Last paused day; null while the pause is running.</summary>
    public DateOnly? To { get; set; }
}

public class WeeklyReview : OwnedEntity
{
    public DateOnly WeekStart { get; set; }
    public int TasksCompleted { get; set; }
    public int TasksPostponed { get; set; }
    public int GoalsProgress { get; set; }
    [MaxLength(4000)] public string? Achievements { get; set; }
    [MaxLength(4000)] public string? Difficulties { get; set; }
    [MaxLength(4000)] public string? NextPriorities { get; set; }
}

public class MonthlyReview : OwnedEntity
{
    public int Year { get; set; }
    public int Month { get; set; }
    [MaxLength(4000)] public string? Achievements { get; set; }
    [MaxLength(4000)] public string? UnfinishedObjectives { get; set; }
    [MaxLength(4000)] public string? LessonsLearned { get; set; }
    [MaxLength(4000)] public string? Notes { get; set; }
    [MaxLength(4000)] public string? NextPriorities { get; set; }
}

public class Income : OwnedEntity
{
    [MaxLength(120)] public string Source { get; set; } = "";
    public decimal Amount { get; set; }
    public DateOnly Date { get; set; }
    [MaxLength(300)] public string? Note { get; set; }
}

public class ExpenseCategory : OwnedEntity
{
    [MaxLength(60)] public string Name { get; set; } = "";
    public List<Expense> Expenses { get; set; } = [];
}

public class Expense : OwnedEntity
{
    public int ExpenseCategoryId { get; set; }
    public ExpenseCategory ExpenseCategory { get; set; } = null!;
    [MaxLength(120)] public string Label { get; set; } = "";
    public decimal Amount { get; set; }
    public DateOnly Date { get; set; }
    [MaxLength(300)] public string? Note { get; set; }
}

/// <summary>Monthly spending limit for one category.</summary>
public class Budget : OwnedEntity
{
    public int ExpenseCategoryId { get; set; }
    public ExpenseCategory ExpenseCategory { get; set; } = null!;
    public int Year { get; set; }
    public int Month { get; set; }
    public decimal Amount { get; set; }
}

public class SavingsGoal : OwnedEntity
{
    [MaxLength(120)] public string Name { get; set; } = "";
    public decimal TargetAmount { get; set; }
    public DateOnly? TargetDate { get; set; }
    public List<SavingsContribution> Contributions { get; set; } = [];
}

/// <summary>A deposit (positive) or withdrawal (negative).</summary>
public class SavingsContribution : OwnedEntity
{
    public int SavingsGoalId { get; set; }
    public SavingsGoal SavingsGoal { get; set; } = null!;
    public decimal Amount { get; set; }
    public DateOnly Date { get; set; }
}
