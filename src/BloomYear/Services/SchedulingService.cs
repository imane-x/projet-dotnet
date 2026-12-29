using BloomYear.Infrastructure;
using BloomYear.Models.Entities;

namespace BloomYear.Services;

public record TimeRange(DateTime Start, DateTime End) { public int Minutes => (int)(End - Start).TotalMinutes; }
public record Window(DayOfWeek Day, TimeOnly Start, TimeOnly End);
/// <summary>Minutes is the work that has no time slot yet.</summary>
public record WorkItem(int TaskId, string Title, Priority Priority, DateOnly? Due, int Minutes);
public record Placement(int TaskId, DateTime Start, DateTime End, bool AfterDeadline, string Reason);
public record Unplaced(int TaskId, string Title, int Minutes);
/// <summary>Remaining is the free time left after all placements.</summary>
public record ScheduleResult(List<Placement> Placements, List<Unplaced> Unplaced, List<TimeRange> Remaining);
public record DeadlineConflict(DateOnly Due, int NeededMinutes, int FreeMinutes, List<string> Titles);
public record Move(int TaskId, string Title, Priority Priority, DateOnly? From, DateOnly To, int Minutes, string Reason);

/// <summary>
/// Pure scheduling rules: no database, no clock, no randomness. The same input always gives the same plan.
/// Placement order: earliest deadline first; a High task is treated as due 1 day earlier and an Urgent one 2 days
/// earlier; undated tasks come last, by priority. Work goes to the earliest free time, in sessions of 15 to 120 minutes.
/// </summary>
public class SchedulingService
{
    public const int MaxSession = 120, MinSession = 15;

    /// <summary>Free time = availability windows minus busy periods, never before <paramref name="notBefore"/>.</summary>
    public List<TimeRange> FreeTime(IEnumerable<Window> windows, IEnumerable<TimeRange> busy, DateOnly from, DateOnly to, DateTime notBefore)
    {
        var byDay = windows.ToLookup(w => w.Day);
        var blocked = busy.OrderBy(b => b.Start).ToList();
        var free = new List<TimeRange>();
        foreach (var day in from.To(to))
            foreach (var (s, e) in Merge(byDay[day.DayOfWeek]))
            {
                var cursor = Max(day.At(s), notBefore);
                var end = day.At(e);
                foreach (var b in blocked.Where(b => b.End > cursor && b.Start < end))
                {
                    if (b.Start > cursor) free.Add(new(cursor, b.Start));
                    cursor = Max(cursor, b.End);
                }
                if (cursor < end) free.Add(new(cursor, end));
            }
        return free;
    }

    public ScheduleResult Schedule(IEnumerable<WorkItem> work, IEnumerable<TimeRange> freeTime)
    {
        var free = freeTime.Where(f => f.Minutes >= MinSession).OrderBy(f => f.Start).ToList();
        var placements = new List<Placement>();
        var unplaced = new List<Unplaced>();
        foreach (var task in Order(work))
        {
            var left = task.Minutes;
            while (left > 0)
            {
                var want = Math.Min(left, MaxSession);
                bool InTime(TimeRange f) => task.Due is not { } due || DateOnly.FromDateTime(f.Start) <= due;
                // Prefer a slot that holds the whole session before the deadline, then a partial one, then a later date.
                var i = free.FindIndex(f => InTime(f) && f.Minutes >= want);
                if (i < 0) i = free.FindIndex(InTime);
                if (i < 0) i = free.FindIndex(f => f.Minutes >= want);
                if (i < 0 && free.Count > 0) i = 0;
                if (i < 0) { unplaced.Add(new(task.TaskId, task.Title, left)); break; }

                var slot = free[i];
                var minutes = Math.Min(want, slot.Minutes);
                var end = slot.Start.AddMinutes(minutes);
                var late = !InTime(slot);
                placements.Add(new(task.TaskId, slot.Start, end, late, Explain(task, late)));
                left -= minutes;
                free.RemoveAt(i);
                if ((slot.End - end).TotalMinutes >= MinSession) free.Insert(i, new(end, slot.End));
            }
        }
        return new(placements, unplaced, free);
    }

    /// <summary>
    /// Earliest-deadline-first feasibility: for each deadline, all work due by then must fit in the free time until then.
    /// </summary>
    public List<DeadlineConflict> DeadlineConflicts(IEnumerable<WorkItem> work, IReadOnlyCollection<TimeRange> free)
    {
        var dated = work.Where(w => w.Due != null && w.Minutes > 0).OrderBy(w => w.Due).ToList();
        var conflicts = new List<DeadlineConflict>();
        foreach (var due in dated.Select(w => w.Due!.Value).Distinct())
        {
            var until = dated.Where(w => w.Due <= due).ToList();
            var need = until.Sum(w => w.Minutes);
            var have = free.Where(f => DateOnly.FromDateTime(f.Start) <= due).Sum(f => f.Minutes);
            if (need > have) conflicts.Add(new(due, need, have, until.Select(w => w.Title).ToList()));
        }
        return conflicts;
    }

    /// <summary>
    /// Which tasks to move out of an overloaded period: lowest priority first, then latest deadline, until the excess is
    /// gone. Each goes to the first later day that still has room for it. Tasks without such a day are left out.
    /// </summary>
    public List<Move> SuggestMoves(IEnumerable<WorkItem> work, int excessMinutes, DateOnly periodEnd, IEnumerable<TimeRange> laterFree, ISet<int>? skip = null)
    {
        var room = laterFree.GroupBy(f => DateOnly.FromDateTime(f.Start)).Where(g => g.Key > periodEnd)
            .OrderBy(g => g.Key).Select(g => (Day: g.Key, Left: g.Sum(f => f.Minutes))).ToList();
        var moves = new List<Move>();
        foreach (var t in work.Where(w => w.Minutes > 0 && skip?.Contains(w.TaskId) != true)
                     .OrderBy(w => w.Priority).ThenByDescending(w => w.Due ?? DateOnly.MaxValue).ThenBy(w => w.TaskId))
        {
            if (excessMinutes <= 0) break;
            // Long tasks can span days: finish on the first day by which the cumulative room is enough.
            var sum = 0;
            var i = room.FindIndex(r => (sum += r.Left) >= t.Minutes);
            if (i < 0) continue;
            var left = t.Minutes;
            for (var k = 0; k <= i; k++) { var use = Math.Min(left, room[k].Left); room[k] = (room[k].Day, room[k].Left - use); left -= use; }
            excessMinutes -= t.Minutes;
            moves.Add(new(t.TaskId, t.Title, t.Priority, t.Due, room[i].Day, t.Minutes,
                $"{t.Priority.Label()} priority. Moving it frees {Fmt.Minutes(t.Minutes)}, and there is room by {Fmt.Day(room[i].Day)}."));
        }
        return moves;
    }

    /// <summary>Pairs of entries that overlap in time.</summary>
    public List<(T A, T B)> Overlaps<T>(IEnumerable<T> items, Func<T, TimeRange> range)
    {
        var list = items.OrderBy(i => range(i).Start).ToList();
        var result = new List<(T, T)>();
        for (var i = 0; i < list.Count; i++)
            for (var j = i + 1; j < list.Count && range(list[j]).Start < range(list[i]).End; j++) result.Add((list[i], list[j]));
        return result;
    }

    public static IEnumerable<WorkItem> Order(IEnumerable<WorkItem> work) => work.Where(w => w.Minutes > 0)
        .OrderBy(w => w.Due?.AddDays(-Math.Max(0, (int)w.Priority - 1)) ?? DateOnly.MaxValue)
        .ThenByDescending(w => w.Priority).ThenBy(w => w.TaskId);

    private static string Explain(WorkItem t, bool late) =>
        late ? $"No free time was left before the deadline ({Fmt.Day(t.Due!.Value)}). Accepting also moves the due date."
        : t.Due is { } d ? $"{t.Priority.Label()} priority, due {Fmt.Day(d)}." : $"{t.Priority.Label()} priority, no due date.";

    private static IEnumerable<(TimeOnly, TimeOnly)> Merge(IEnumerable<Window> windows)
    {
        (TimeOnly S, TimeOnly E)? cur = null;
        foreach (var w in windows.OrderBy(w => w.Start))
        {
            if (cur is { } c && w.Start <= c.E) cur = (c.S, w.End > c.E ? w.End : c.E);
            else { if (cur is { } done) yield return done; cur = (w.Start, w.End); }
        }
        if (cur is { } last) yield return last;
    }
    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;
}
