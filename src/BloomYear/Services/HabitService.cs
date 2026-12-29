using BloomYear.Data;
using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace BloomYear.Services;

/// <summary>
/// Consistency = check-ins / planned check-ins, computed week by week. Paused days and days before the start are never planned,
/// and today only counts once it is checked: nobody is behind on a day that is not over.
/// "n times per week" is prorated on the days elapsed, so an unfinished week is not counted as missed.
/// </summary>
public static class HabitStats
{
    public static bool IsPaused(Habit h, DateOnly d) => h.Pauses.Any(p => p.From <= d && (p.To is null || d <= p.To));
    public static bool IsActive(Habit h, DateOnly d) => d >= h.StartDate && !IsPaused(h, d);
    /// <summary>Planned on that precise day. A weekly habit can be done on any active day.</summary>
    public static bool IsPlanned(Habit h, DateOnly d) => IsActive(h, d) && (h.Frequency != HabitFrequency.Custom || (h.DaysMask >> (int)d.DayOfWeek & 1) == 1);

    public static (int Done, int Expected) Consistency(Habit h, DateOnly from, DateOnly to, DateOnly today)
    {
        if (to > today) to = today;
        if (from < h.StartDate) from = h.StartDate;
        int done = 0, expected = 0;
        for (var week = from.Monday(); week <= to; week = week.AddDays(7))
        {
            var first = week < from ? from : week;
            var last = week.AddDays(6) > to ? to : week.AddDays(6);
            var checks = h.Entries.Where(e => e.Date >= first && e.Date <= last).Select(e => e.Date).ToHashSet();
            var days = first.To(last).Where(d => IsPlanned(h, d) && (d < today || checks.Contains(d))).Count();
            if (h.Frequency == HabitFrequency.Weekly)
            {
                var got = Math.Min(checks.Count, h.TimesPerWeek);
                done += got;
                expected += Math.Max(got, h.TimesPerWeek * days / 7);
            }
            else { done += Math.Min(checks.Count, days); expected += days; }
        }
        return (done, expected);
    }

    public static int WeekGoal(Habit h) => h.Frequency switch
    {
        HabitFrequency.Daily => 7, HabitFrequency.Weekly => h.TimesPerWeek, _ => System.Numerics.BitOperations.PopCount((uint)h.DaysMask)
    };

    /// <summary>Longest run of consecutive finished or current weeks in which the weekly goal was met.</summary>
    public static int BestRunWeeks(Habit h, DateOnly today)
    {
        int best = 0, run = 0;
        for (var w = h.StartDate.Monday(); w <= today; w = w.AddDays(7))
        {
            var (done, expected) = Consistency(h, w, w.AddDays(6), today);
            if (expected == 0) continue; // fully paused weeks neither extend nor break a run
            run = done >= expected ? run + 1 : 0;
            best = Math.Max(best, run);
        }
        return best;
    }
}

public class HabitService(BloomDbContext db, CurrentUser user)
{
    private IQueryable<Habit> Full => db.Habits.AsNoTracking().Include(h => h.Entries).Include(h => h.Pauses).AsSplitQuery();
    public Task<List<Habit>> AllAsync() => Full.OrderBy(h => h.Name).ToListAsync();

    public static string FrequencyText(Habit h) => h.Frequency switch
    {
        HabitFrequency.Daily => "Every day",
        HabitFrequency.Weekly => h.TimesPerWeek == 1 ? "Once a week" : $"{h.TimesPerWeek} times a week",
        _ => string.Join(", ", DaysOf(h.DaysMask).Select(d => d.ToString()[..3]))
    };
    private static IEnumerable<DayOfWeek> DaysOf(int mask) => Enumerable.Range(1, 7).Select(i => (DayOfWeek)(i % 7)).Where(d => (mask >> (int)d & 1) == 1);

    private HabitDay Day(Habit h, DateOnly d)
    {
        var done = h.Entries.Any(e => e.Date == d);
        var active = HabitStats.IsActive(h, d);
        var state = done ? HabitDayState.Done : d < h.StartDate ? HabitDayState.Unavailable : !active ? HabitDayState.Paused
            : h.Frequency != HabitFrequency.Weekly && HabitStats.IsPlanned(h, d) ? HabitDayState.Planned : HabitDayState.Optional;
        return new(d, state, d <= user.Today && (done || active));
    }

    private HabitRow Row(Habit h, DateOnly monday)
    {
        var today = user.Today;
        var (done, expected) = HabitStats.Consistency(h, today.MonthStart(), today, today);
        return new(h.Id, h.Name, FrequencyText(h), h.IsPaused, monday.To(monday.AddDays(6)).Select(d => Day(h, d)).ToList(),
            h.Entries.Count(e => e.Date >= monday && e.Date <= monday.AddDays(6)), HabitStats.WeekGoal(h), Fmt.Percent(done, expected), expected > 0);
    }

    public async Task<HabitWeekVm> WeekAsync(DateOnly day)
    {
        var monday = day.Monday();
        var rows = (await AllAsync()).Select(h => Row(h, monday)).ToList();
        return new(monday, user.Today, rows.Where(r => !r.IsPaused).ToList(), rows.Where(r => r.IsPaused).ToList());
    }

    public async Task<HabitDetailsVm?> DetailsAsync(int id, DateOnly? month)
    {
        var h = await Full.FirstOrDefaultAsync(h => h.Id == id);
        if (h is null) return null;
        var today = user.Today;
        var m = (month ?? today).MonthStart();
        var (done, expected) = HabitStats.Consistency(h, m, m.MonthEnd(), today);
        var months = Enumerable.Range(0, 6).Select(i => today.MonthStart().AddMonths(i - 5)).Where(x => x.MonthEnd() >= h.StartDate).ToList();
        var chart = new ChartVm("Consistency by month", "bar", months.Select(x => x.ToString("MMM")).ToList(),
            [new("Consistency", months.Select(x => { var (d, e) = HabitStats.Consistency(h, x, x.MonthEnd(), today); return (decimal)Fmt.Percent(d, e); }).ToList())], "%", 180, 100);
        return new(Row(h, today.Monday()), h.Description, h.StartDate, m, m.To(m.MonthEnd()).Select(d => Day(h, d)).ToList(), done, expected, h.Entries.Count,
            HabitStats.BestRunWeeks(h, today), chart, h.Entries.Select(e => e.Date).OrderDescending().Take(30).ToList(), today);
    }

    public async Task<HabitForm?> FormAsync(int id) => await db.Habits.AsNoTracking().FirstOrDefaultAsync(h => h.Id == id) is not { } h ? null : new()
    {
        Name = h.Name, Description = h.Description, Category = h.Category, Frequency = h.Frequency, TimesPerWeek = h.TimesPerWeek, Days = DaysOf(h.DaysMask).ToList(), StartDate = h.StartDate
    };

    public async Task<int?> SaveAsync(int? id, HabitForm f)
    {
        var h = id is null ? new Habit() : await db.Habits.FirstOrDefaultAsync(h => h.Id == id);
        if (h is null) return null;
        h.Name = f.Name.Trim(); h.Description = f.Description?.Trim(); h.Category = f.Category; h.Frequency = f.Frequency; h.TimesPerWeek = f.TimesPerWeek;
        h.DaysMask = f.Frequency == HabitFrequency.Custom ? f.Days.Distinct().Sum(d => 1 << (int)d) : 0;
        h.StartDate = f.StartDate;
        if (id is null) db.Habits.Add(h);
        await db.SaveChangesAsync();
        return h.Id;
    }

    /// <summary>Checks or unchecks a day.</summary>
    public async Task<bool> ToggleAsync(int id, DateOnly date)
    {
        var h = await db.Habits.Include(h => h.Pauses).Include(h => h.Entries.Where(e => e.Date == date)).FirstOrDefaultAsync(h => h.Id == id);
        if (h is null) return false;
        if (h.Entries.FirstOrDefault() is { } done) db.HabitEntries.Remove(done);
        else
        {
            if (date > user.Today) throw new RuleException("You can only check in for today or earlier.");
            if (date < h.StartDate) throw new RuleException("This habit starts later. Change its start date to record earlier days.");
            if (HabitStats.IsPaused(h, date)) throw new RuleException("This habit was paused on that day.");
            db.HabitEntries.Add(new() { HabitId = id, Date = date });
        }
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<bool> SetPausedAsync(int id, bool paused)
    {
        var today = user.Today;
        var h = await db.Habits.Include(h => h.Pauses).Include(h => h.Entries.Where(e => e.Date == today)).FirstOrDefaultAsync(h => h.Id == id);
        if (h is null) return false;
        if (h.IsPaused == paused) return true;
        h.IsPaused = paused;
        // A day that was already checked keeps its check-in, so the pause starts the day after.
        if (paused) h.Pauses.Add(new() { From = h.Entries.Count > 0 ? today.AddDays(1) : today });
        else if (h.Pauses.FirstOrDefault(p => p.To is null) is { } open)
            if (open.From >= today) db.HabitPauses.Remove(open); else open.To = today.AddDays(-1);
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<bool> DeleteAsync(int id)
    {
        var h = await db.Habits.FirstOrDefaultAsync(h => h.Id == id);
        if (h is null) return false;
        db.Habits.Remove(h);
        await db.SaveChangesAsync();
        return true;
    }
}
