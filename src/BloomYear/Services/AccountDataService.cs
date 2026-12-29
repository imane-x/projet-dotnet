using BloomYear.Data;
using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BloomYear.Services;

/// <summary>Creates the starting records of an account and erases everything when it is deleted.</summary>
public class AccountDataService(BloomDbContext db, CurrentUser user, FinanceService finance)
{
    public async Task InitialiseAsync(ApplicationUser account)
    {
        user.Impersonate(account);
        db.NotificationPreferences.Add(new());
        finance.AddDefaultCategories();
        await db.SaveChangesAsync();
    }

    /// <summary>Removes all personal records of the signed-in user, children first, then the account itself, in one transaction.</summary>
    public async Task DeleteEverythingAsync()
    {
        var id = user.RequiredId;
        await using var tx = await db.Database.BeginTransactionAsync();
        await Clear<ChatMessage>(); await Clear<Notification>(); await Clear<NotificationPreference>(); await Clear<Reminder>(); await Clear<CalendarEvent>();
        await Clear<PlanSuggestion>(); await Clear<ScheduledBlock>(); await Clear<AvailabilitySlot>(); await Clear<TaskHistory>(); await Clear<TaskItem>();
        await Clear<GoalMilestone>(); await Clear<Goal>(); await Clear<MonthlyPlan>(); await Clear<YearPlan>();
        await Clear<HabitEntry>(); await Clear<HabitPause>(); await Clear<Habit>(); await Clear<WeeklyReview>(); await Clear<MonthlyReview>();
        await Clear<Income>(); await Clear<Expense>(); await Clear<Budget>(); await Clear<ExpenseCategory>(); await Clear<SavingsContribution>(); await Clear<SavingsGoal>();
        await db.Users.Where(u => u.Id == id).ExecuteDeleteAsync(); // logins, claims and tokens cascade
        await tx.CommitAsync();
    }
    /// <summary>The query filter limits this to the current user.</summary>
    private Task<int> Clear<T>() where T : class, IOwned => db.Set<T>().ExecuteDeleteAsync();
}
