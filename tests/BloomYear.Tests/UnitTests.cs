using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Services;

namespace BloomYear.Tests;

public class SchedulingTests
{
    private static readonly DateOnly Mon = new(2027, 3, 8);
    private readonly SchedulingService _s = new();
    private static readonly Window[] Evenings = [new(DayOfWeek.Monday, new(18, 0), new(20, 0)), new(DayOfWeek.Tuesday, new(18, 0), new(20, 0))];
    private static DateTime At(int day, int h, int m = 0) => Mon.AddDays(day).At(new(h, m));
    private List<TimeRange> Free(params TimeRange[] busy) => _s.FreeTime(Evenings, busy, Mon, Mon.AddDays(6), Mon.Midnight());

    [Fact] public void Free_time_excludes_events_and_the_past()
    {
        var free = _s.FreeTime(Evenings, [new(At(1, 18, 30), At(1, 19))], Mon, Mon.AddDays(6), At(0, 19));
        Assert.Equal([new(At(0, 19), At(0, 20)), new(At(1, 18), At(1, 18, 30)), new(At(1, 19), At(1, 20))], free);
    }
    [Fact] public void Overlapping_windows_are_not_counted_twice() =>
        Assert.Equal(180, _s.FreeTime([.. Evenings.Take(1), new(DayOfWeek.Monday, new(19, 0), new(21, 0))], [], Mon, Mon, Mon.Midnight()).Sum(f => f.Minutes));

    [Fact] public void Earliest_deadline_first_then_priority()
    {
        var plan = _s.Schedule([new(1, "later", Priority.Medium, Mon.AddDays(5), 60), new(2, "soon", Priority.Low, Mon, 60), new(3, "undated", Priority.Urgent, null, 60)], Free());
        Assert.Equal([2, 1, 3], plan.Placements.Select(p => p.TaskId));
        Assert.All(plan.Placements, p => Assert.False(p.AfterDeadline));
    }
    [Fact] public void Placements_never_overlap_and_cover_the_work()
    {
        var plan = _s.Schedule(Enumerable.Range(1, 5).Select(i => new WorkItem(i, $"t{i}", Priority.Medium, Mon.AddDays(3), 45)), Free());
        Assert.Empty(_s.Overlaps(plan.Placements, p => new(p.Start, p.End)));
        Assert.Equal(225, plan.Placements.Sum(p => (int)(p.End - p.Start).TotalMinutes) + plan.Unplaced.Sum(u => u.Minutes));
    }
    [Fact] public void Work_without_room_is_reported()
    {
        var plan = _s.Schedule([new(1, "big", Priority.High, Mon, 300)], Free());
        Assert.Equal(60, Assert.Single(plan.Unplaced).Minutes);
        Assert.Contains(plan.Placements, p => p.AfterDeadline);
    }
    [Fact] public void Competing_deadlines_are_detected()
    {
        var c = Assert.Single(_s.DeadlineConflicts([new(1, "a", Priority.High, Mon, 90), new(2, "b", Priority.High, Mon, 60)], Free()));
        Assert.Equal((150, 120), (c.NeededMinutes, c.FreeMinutes));
    }
    [Fact] public void Lowest_priority_moves_first_and_only_as_much_as_needed()
    {
        var later = _s.FreeTime(Evenings, [], Mon.AddDays(7), Mon.AddDays(13), Mon.Midnight());
        var move = Assert.Single(_s.SuggestMoves([new(1, "urgent", Priority.Urgent, Mon, 120), new(2, "low", Priority.Low, Mon, 60)], 60, Mon.AddDays(6), later));
        Assert.Equal((2, Mon.AddDays(7)), (move.TaskId, move.To));
    }
}

public class GoalProgressTests
{
    private static TaskItem T(bool done) => new() { Status = done ? TaskState.Completed : TaskState.ToDo };
    [Fact] public void Counts_tasks_and_milestones_without_tasks()
    {
        TaskItem a = T(true), b = T(false);
        var g = new Goal { Tasks = [a, b], Milestones = [new() { IsCompleted = true }, new() { Tasks = [a] }] };
        Assert.Equal((2, 3), GoalProgress.Steps(g));
        Assert.Equal(66, GoalProgress.Percent(g));
    }
    [Fact] public void Empty_goal_is_zero() => Assert.Equal(0, GoalProgress.Percent(new()));
    [Fact] public void Completed_goal_is_100() => Assert.Equal(100, GoalProgress.Percent(new() { Status = GoalStatus.Completed }));
    [Theory, InlineData(25, 25), InlineData(300, 100), InlineData(0, 0)]
    public void Measured_goal_is_capped(int current, int expected) => Assert.Equal(expected, GoalProgress.Percent(new() { ProgressMode = ProgressMode.Measured, TargetValue = 100, CurrentValue = current }));
}

public class HabitStatsTests
{
    private static readonly DateOnly Mon = new(2027, 3, 8);
    private static Habit H(HabitFrequency f, params int[] days) => new() { Frequency = f, StartDate = Mon, TimesPerWeek = 3, DaysMask = 0b0101010, Entries = days.Select(d => new HabitEntry { Date = Mon.AddDays(d) }).ToList() };
    private static (int, int) Week(Habit h, int today) => HabitStats.Consistency(h, Mon, Mon.AddDays(6), Mon.AddDays(today));

    [Fact] public void Today_is_not_missed_before_it_is_over() { Assert.Equal((2, 2), Week(H(HabitFrequency.Daily, 0, 1), 2)); Assert.Equal((3, 3), Week(H(HabitFrequency.Daily, 0, 1, 2), 2)); }
    [Fact] public void Missed_days_lower_consistency() => Assert.Equal((5, 7), Week(H(HabitFrequency.Daily, 0, 1, 2, 3, 4), 10));
    [Fact] public void Custom_days_only_count_planned_days() => Assert.Equal((2, 3), Week(H(HabitFrequency.Custom, 0, 2), 10)); // Monday, Wednesday, Friday
    [Fact] public void Weekly_target_is_capped() => Assert.Equal((3, 3), Week(H(HabitFrequency.Weekly, 0, 1, 2, 3, 4), 10));
    [Fact] public void Unfinished_week_is_prorated() => Assert.Equal((1, 1), Week(H(HabitFrequency.Weekly, 0), 3));
    [Fact] public void Paused_days_do_not_count() { var h = H(HabitFrequency.Daily, 0, 1); h.Pauses.Add(new() { From = Mon.AddDays(2), To = Mon.AddDays(6) }); Assert.Equal((2, 2), Week(h, 10)); }
}

public class AssistantRulesTests
{
    private static readonly DateOnly Today = new(2027, 3, 10);
    [Theory]
    [InlineData("I want to learn Java, but I don't know where to start.", "learn Java")]
    [InlineData("i'd like to run 10 km in 3 months", "run 10 km")]
    [InlineData("My goal is to save 3000 by December", "save 3000")]
    public void Extracts_the_topic(string text, string topic) => Assert.Equal(topic, AssistantRules.Topic(text));
    [Theory, InlineData("be better", true), InlineData("improve my life", true), InlineData("be more organized", true), InlineData("learn Java", false), InlineData("run 10 km", false)]
    public void Recognises_vague_goals(string topic, bool vague) => Assert.Equal(vague, AssistantRules.IsVague(topic));
    [Theory, InlineData("in 3 months", "2027-06-10"), InlineData("6 weeks", "2027-04-21"), InlineData("by June", "2027-06-30"), InlineData("in January", "2028-01-31"), InlineData("15 June 2027", "2027-06-15"),
     InlineData("2027-07-01", "2027-07-01"), InlineData("01/07/2027", "2027-07-01"), InlineData("end of the year", "2027-12-31"), InlineData("yesterday", null), InlineData("31/02/2028", null), InlineData("5 hours a week", null), InlineData("2020-01-01", null)]
    public void Understands_dates(string text, string? expected) => Assert.Equal(expected is null ? null : DateOnly.Parse(expected), AssistantRules.ParseTarget(text, Today));
    [Theory, InlineData("5 hours a week", false, 5.0), InlineData("30 minutes a day", true, 3.5), InlineData("4", true, 4.0), InlineData("4", false, null), InlineData("1h per day", true, 7.0), InlineData("run a 2 hour race", false, null), InlineData("500 hours", true, null)]
    public void Understands_weekly_time(string text, bool asked, double? hours) => Assert.Equal((decimal?)hours, AssistantRules.ParseWeeklyHours(text, asked));
    [Theory, InlineData("save 3000 in 6 months", 3000), InlineData("in 30 months", null), InlineData("3,500", 3500), InlineData("nothing", null)]
    public void Understands_amounts(string text, int? amount) => Assert.Equal((decimal?)amount, AssistantRules.ParseAmount(text));
    [Theory, InlineData("learn C#", PlanKind.Programming), InlineData("learn Spanish", PlanKind.Language), InlineData("run a marathon", PlanKind.Fitness), InlineData("paint the house", PlanKind.Generic)]
    public void Classifies(string text, PlanKind kind) => Assert.Equal(kind, AssistantRules.Classify(text));
    [Fact] public void Plan_fits_between_the_dates_and_uses_the_weekly_time()
    {
        var target = Today.AddDays(84);
        var plan = AssistantRules.Spread(AssistantRules.Phases(PlanKind.Programming, "learn Java", Level.Beginner), Today, target, 5);
        Assert.Equal(target, plan[^1].DueDate);
        Assert.All(plan.SelectMany(m => m.Tasks), t => Assert.InRange(t.DueDate, Today, target));
        Assert.Equal(plan.Select(m => m.DueDate), plan.Select(m => m.DueDate).Order());
        Assert.InRange(plan.SelectMany(m => m.Tasks).Sum(t => t.Minutes) / 60.0, 55, 65);
    }
}

public class FormatTests
{
    [Fact] public void Weeks_start_on_monday() { Assert.Equal(new DateOnly(2027, 3, 8), new DateOnly(2027, 3, 14).Monday()); Assert.Equal(new DateOnly(2027, 3, 8), new DateOnly(2027, 3, 8).Monday()); }
    [Theory, InlineData(45, "45 min"), InlineData(60, "1 h"), InlineData(65, "1 h 05")] public void Minutes(int m, string s) => Assert.Equal(s, Fmt.Minutes(m));
}
