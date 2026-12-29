using BloomYear.Data;
using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace BloomYear.Services;

public class YearPlanService(BloomDbContext db, CurrentUser user, GoalService goals, AnalyticsService analytics)
{
    public async Task<YearPlanVm> GetAsync(int year)
    {
        var plan = await db.YearPlans.AsNoTracking().Include(p => p.Months).FirstOrDefaultAsync(p => p.Year == year);
        DateOnly from = new(year, 1, 1), to = new(year, 12, 31);
        var cards = (await goals.WithSteps().AsNoTracking().Where(g => g.TargetDate >= from && g.TargetDate <= to && g.Status != GoalStatus.Archived && g.Status != GoalStatus.Abandoned)
            .OrderBy(g => g.TargetDate).ToListAsync()).Select(goals.Card);
        return new(new()
        {
            Year = year, Theme = plan?.Theme, Vision = plan?.Vision, Months = Enumerable.Range(1, 12).Select(m =>
            {
                var x = plan?.Months.FirstOrDefault(p => p.Month == m);
                return new MonthForm { Month = m, Focus = x?.Focus, Priorities = x?.Priorities };
            }).ToList()
        }, cards.ToLookup(c => c.TargetDate.Month), await analytics.PetalsAsync(year), user.Today);
    }

    public async Task SaveAsync(int year, YearPlanForm f)
    {
        var plan = await db.YearPlans.Include(p => p.Months).FirstOrDefaultAsync(p => p.Year == year) ?? db.YearPlans.Add(new() { Year = year }).Entity;
        plan.Theme = f.Theme?.Trim(); plan.Vision = f.Vision?.Trim();
        foreach (var m in f.Months.DistinctBy(m => m.Month))
        {
            var row = plan.Months.FirstOrDefault(x => x.Month == m.Month);
            if (string.IsNullOrWhiteSpace(m.Focus) && string.IsNullOrWhiteSpace(m.Priorities)) { if (row != null) db.MonthlyPlans.Remove(row); continue; }
            if (row is null) plan.Months.Add(row = new() { Month = m.Month });
            row.Focus = m.Focus?.Trim(); row.Priorities = m.Priorities?.Trim();
        }
        await db.SaveChangesAsync();
    }
}
