using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace BloomYear.Data;

/// <summary>
/// Data isolation lives here, not in the controllers:
/// 1. every IOwned entity has a query filter on the current user, so another user's row is simply not found;
/// 2. SaveChanges stamps the owner on new rows and refuses to write a row owned by somebody else.
/// </summary>
public class BloomDbContext(DbContextOptions<BloomDbContext> options, CurrentUser user) : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<YearPlan> YearPlans => Set<YearPlan>();
    public DbSet<MonthlyPlan> MonthlyPlans => Set<MonthlyPlan>();
    public DbSet<Goal> Goals => Set<Goal>();
    public DbSet<GoalMilestone> Milestones => Set<GoalMilestone>();
    public DbSet<TaskItem> Tasks => Set<TaskItem>();
    public DbSet<TaskHistory> TaskHistory => Set<TaskHistory>();
    public DbSet<AvailabilitySlot> Availability => Set<AvailabilitySlot>();
    public DbSet<ScheduledBlock> Blocks => Set<ScheduledBlock>();
    public DbSet<PlanSuggestion> Suggestions => Set<PlanSuggestion>();
    public DbSet<CalendarEvent> Events => Set<CalendarEvent>();
    public DbSet<Reminder> Reminders => Set<Reminder>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();
    public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();
    public DbSet<Habit> Habits => Set<Habit>();
    public DbSet<HabitEntry> HabitEntries => Set<HabitEntry>();
    public DbSet<HabitPause> HabitPauses => Set<HabitPause>();
    public DbSet<WeeklyReview> WeeklyReviews => Set<WeeklyReview>();
    public DbSet<MonthlyReview> MonthlyReviews => Set<MonthlyReview>();
    public DbSet<Income> Incomes => Set<Income>();
    public DbSet<ExpenseCategory> ExpenseCategories => Set<ExpenseCategory>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<Budget> Budgets => Set<Budget>();
    public DbSet<SavingsGoal> SavingsGoals => Set<SavingsGoal>();
    public DbSet<SavingsContribution> SavingsContributions => Set<SavingsContribution>();

    public string? CurrentUserId => user.UserId;

    protected override void ConfigureConventions(ModelConfigurationBuilder c) => c.Properties<decimal>().HavePrecision(18, 2);

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);
        foreach (var type in b.Model.GetEntityTypes().Where(t => typeof(IOwned).IsAssignableFrom(t.ClrType)).ToList())
            GetType().GetMethod(nameof(ConfigureOwned), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .MakeGenericMethod(type.ClrType).Invoke(this, [b]);

        b.Entity<YearPlan>().HasIndex(x => new { x.UserId, x.Year }).IsUnique();
        b.Entity<MonthlyPlan>(e =>
        {
            e.HasIndex(x => new { x.YearPlanId, x.Month }).IsUnique();
            e.ToTable(t => t.HasCheckConstraint("CK_MonthlyPlan_Month", "[Month] BETWEEN 1 AND 12"));
        });
        b.Entity<Goal>(e =>
        {
            // SQL Server allows a single cascade path per table, so optional links use NoAction and services unlink first.
            e.HasOne(x => x.YearPlan).WithMany(x => x.Goals).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x => new { x.UserId, x.Status });
            e.ToTable(t =>
            {
                t.HasCheckConstraint("CK_Goal_Dates", "[TargetDate] >= [StartDate]");
                t.HasCheckConstraint("CK_Goal_Target", "[TargetValue] IS NULL OR [TargetValue] > 0");
            });
        });
        b.Entity<GoalMilestone>(e => { e.ToTable("GoalMilestones"); e.Ignore(x => x.IsDone); });
        b.Entity<TaskItem>(e =>
        {
            e.HasOne(x => x.Goal).WithMany(x => x.Tasks).OnDelete(DeleteBehavior.NoAction);
            e.HasOne(x => x.Milestone).WithMany(x => x.Tasks).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x => new { x.UserId, x.Status, x.DueDate });
            e.HasIndex(x => new { x.UserId, x.CompletedOn });
            e.ToTable("TaskItems", t =>
            {
                t.HasCheckConstraint("CK_Task_Estimate", "[EstimatedMinutes] BETWEEN 5 AND 6000");
                t.HasCheckConstraint("CK_Task_Completed", "([Status] = 2 AND [CompletedOn] IS NOT NULL) OR ([Status] <> 2 AND [CompletedOn] IS NULL)");
            });
        });
        b.Entity<TaskHistory>(e =>
        {
            e.HasOne(x => x.TaskItem).WithMany().OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.UserId, x.OccurredOn });
        });
        b.Entity<AvailabilitySlot>().ToTable(t => t.HasCheckConstraint("CK_Availability_Range", "[End] > [Start]"));
        b.Entity<ScheduledBlock>(e =>
        {
            e.Ignore(x => x.Minutes);
            e.HasIndex(x => new { x.UserId, x.Start });
            e.ToTable("ScheduledBlocks", t => t.HasCheckConstraint("CK_Block_Range", "[End] > [Start]"));
        });
        b.Entity<PlanSuggestion>().HasIndex(x => new { x.UserId, x.Status });
        b.Entity<CalendarEvent>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.Start });
            e.ToTable("CalendarEvents", t => t.HasCheckConstraint("CK_Event_Range", "[End] > [Start]"));
        });
        b.Entity<Reminder>(e =>
        {
            e.HasOne(x => x.CalendarEvent).WithMany(x => x.Reminders).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.UserId, x.IsDelivered, x.RemindAt });
        });
        b.Entity<Notification>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.DedupKey }).IsUnique();
            e.HasIndex(x => new { x.UserId, x.IsDismissed, x.IsRead });
        });
        b.Entity<NotificationPreference>().HasIndex(x => x.UserId).IsUnique();
        b.Entity<HabitEntry>().HasIndex(x => new { x.HabitId, x.Date }).IsUnique();
        b.Entity<Habit>().ToTable(t => t.HasCheckConstraint("CK_Habit_Times", "[TimesPerWeek] BETWEEN 1 AND 7"));
        b.Entity<WeeklyReview>().HasIndex(x => new { x.UserId, x.WeekStart }).IsUnique();
        b.Entity<MonthlyReview>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.Year, x.Month }).IsUnique();
            e.ToTable(t => t.HasCheckConstraint("CK_MonthlyReview_Month", "[Month] BETWEEN 1 AND 12"));
        });
        b.Entity<Income>(e => { e.HasIndex(x => new { x.UserId, x.Date }); e.ToTable(t => t.HasCheckConstraint("CK_Income_Amount", "[Amount] > 0")); });
        b.Entity<ExpenseCategory>().HasIndex(x => new { x.UserId, x.Name }).IsUnique();
        b.Entity<Expense>(e =>
        {
            e.HasOne(x => x.ExpenseCategory).WithMany(x => x.Expenses).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.UserId, x.Date });
            e.ToTable(t => t.HasCheckConstraint("CK_Expense_Amount", "[Amount] > 0"));
        });
        b.Entity<Budget>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.Year, x.Month, x.ExpenseCategoryId }).IsUnique();
            e.ToTable(t => t.HasCheckConstraint("CK_Budget_Amount", "[Amount] > 0"));
        });
        b.Entity<SavingsGoal>().ToTable(t => t.HasCheckConstraint("CK_Savings_Target", "[TargetAmount] > 0"));
    }

    private void ConfigureOwned<T>(ModelBuilder b) where T : class, IOwned
    {
        b.Entity<T>().HasQueryFilter(x => x.UserId == CurrentUserId);
        // No cascade from the user: several paths would reach the same tables. AccountDataService deletes in order.
        b.Entity<T>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess) { Guard(); return base.SaveChanges(acceptAllChangesOnSuccess); }
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    { Guard(); return base.SaveChangesAsync(acceptAllChangesOnSuccess, ct); }

    private void Guard()
    {
        foreach (var e in ChangeTracker.Entries<IOwned>())
        {
            if (e.State is EntityState.Unchanged or EntityState.Detached) continue;
            var me = user.RequiredId;
            if (e.State == EntityState.Added && e.Entity.UserId == "") e.Entity.UserId = me;
            if (e.Entity.UserId != me || (e.State != EntityState.Added && (string?)e.Property(x => x.UserId).OriginalValue != me))
                throw new UnauthorizedAccessException("Attempt to write a record owned by another account.");
            if (e.Entity is OwnedEntity o)
            {
                if (e.State == EntityState.Added) o.CreatedAt = user.UtcNow;
                if (e.State != EntityState.Deleted) o.UpdatedAt = user.UtcNow;
            }
        }
    }
}
