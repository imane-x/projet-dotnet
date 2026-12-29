using BloomYear.Data;
using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace BloomYear.Services;

/// <summary>Reviews combine the facts of the period, computed from the database, with what the user writes.</summary>
public class ReviewService(BloomDbContext db, CurrentUser user, AnalyticsService analytics)
{
    private static string? Excerpt(string? s) => s is null || s.Length <= 140 ? s : s[..139] + "…";

    public async Task<ReviewIndexVm> IndexAsync()
    {
        var weekly = await db.WeeklyReviews.AsNoTracking().OrderByDescending(r => r.WeekStart).ToListAsync();
        var monthly = await db.MonthlyReviews.AsNoTracking().OrderByDescending(r => r.Year).ThenByDescending(r => r.Month).ToListAsync();
        var today = user.Today;
        return new(today, weekly.Select(r => new WeeklyRow(r.WeekStart, r.TasksCompleted, r.TasksPostponed, r.GoalsProgress, Excerpt(r.Achievements ?? r.Difficulties ?? r.NextPriorities))).ToList(),
            monthly.Select(r => new MonthlyRow(r.Year, r.Month, Excerpt(r.Achievements ?? r.LessonsLearned ?? r.Notes))).ToList(),
            weekly.Any(r => r.WeekStart == today.Monday()), monthly.Any(r => r.Year == today.Year && r.Month == today.Month));
    }

    public async Task<WeeklyReviewVm> WeeklyAsync(DateOnly any)
    {
        var start = any.Monday();
        if (start > user.Today) throw new RuleException("This week has not started yet.");
        var previous = start.AddDays(-7);
        var r = await db.WeeklyReviews.AsNoTracking().FirstOrDefaultAsync(r => r.WeekStart == start);
        return new(new() { Achievements = r?.Achievements, Difficulties = r?.Difficulties, NextPriorities = r?.NextPriorities }, await analytics.FactsAsync(start, start.AddDays(6)),
            await db.WeeklyReviews.Where(x => x.WeekStart == previous).Select(x => x.NextPriorities).FirstOrDefaultAsync(), r != null, user.Today);
    }

    public async Task SaveWeeklyAsync(DateOnly any, WeeklyReviewForm f)
    {
        var start = any.Monday();
        if (start > user.Today) throw new RuleException("This week has not started yet.");
        var facts = await analytics.FactsAsync(start, start.AddDays(6));
        var r = await db.WeeklyReviews.FirstOrDefaultAsync(r => r.WeekStart == start) ?? db.WeeklyReviews.Add(new() { WeekStart = start }).Entity;
        r.Achievements = f.Achievements?.Trim(); r.Difficulties = f.Difficulties?.Trim(); r.NextPriorities = f.NextPriorities?.Trim();
        r.TasksCompleted = facts.Completed.Count; r.TasksPostponed = facts.Postponed.Count; r.GoalsProgress = facts.GoalsProgress;
        await db.SaveChangesAsync();
    }

    public async Task<bool> DeleteWeeklyAsync(DateOnly start)
    {
        var r = await db.WeeklyReviews.FirstOrDefaultAsync(r => r.WeekStart == start);
        if (r is null) return false;
        db.Remove(r); await db.SaveChangesAsync(); return true;
    }

    public async Task<MonthlyReviewVm> MonthlyAsync(DateOnly any)
    {
        var start = any.MonthStart();
        if (start > user.Today) throw new RuleException("This month has not started yet.");
        var p = start.AddMonths(-1);
        var r = await db.MonthlyReviews.AsNoTracking().FirstOrDefaultAsync(r => r.Year == start.Year && r.Month == start.Month);
        return new(new() { Achievements = r?.Achievements, UnfinishedObjectives = r?.UnfinishedObjectives, LessonsLearned = r?.LessonsLearned, Notes = r?.Notes, NextPriorities = r?.NextPriorities },
            await analytics.FactsAsync(start, start.MonthEnd()),
            await db.MonthlyReviews.Where(x => x.Year == p.Year && x.Month == p.Month).Select(x => x.NextPriorities).FirstOrDefaultAsync(), r != null, user.Today);
    }

    public async Task SaveMonthlyAsync(DateOnly any, MonthlyReviewForm f)
    {
        var start = any.MonthStart();
        if (start > user.Today) throw new RuleException("This month has not started yet.");
        var r = await db.MonthlyReviews.FirstOrDefaultAsync(r => r.Year == start.Year && r.Month == start.Month)
            ?? db.MonthlyReviews.Add(new() { Year = start.Year, Month = start.Month }).Entity;
        r.Achievements = f.Achievements?.Trim(); r.UnfinishedObjectives = f.UnfinishedObjectives?.Trim(); r.LessonsLearned = f.LessonsLearned?.Trim();
        r.Notes = f.Notes?.Trim(); r.NextPriorities = f.NextPriorities?.Trim();
        await db.SaveChangesAsync();
    }

    public async Task<bool> DeleteMonthlyAsync(DateOnly start)
    {
        var r = await db.MonthlyReviews.FirstOrDefaultAsync(r => r.Year == start.Year && r.Month == start.Month);
        if (r is null) return false;
        db.Remove(r); await db.SaveChangesAsync(); return true;
    }
}
