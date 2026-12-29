using BloomYear.Data;
using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Models.ViewModels;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace BloomYear.Services;

/// <summary>PDF reports. All figures come from the same services as the pages, so a report always matches the screen.</summary>
public class ReportService(BloomDbContext db, CurrentUser user, AnalyticsService analytics, GoalService goals)
{
    private const string Forest = "#294536", Sage = "#82977D", Cream = "#F8F5ED", Ink = "#26312B", Muted = "#5D6B62", Line = "#DDD9CC";

    public async Task<byte[]> MonthlyAsync(DateOnly month)
    {
        DateOnly from = month.MonthStart(), to = month.MonthEnd();
        var facts = await analytics.FactsAsync(from, to);
        var a = await analytics.RangeAsync(from, to);
        var review = await db.MonthlyReviews.AsNoTracking().FirstOrDefaultAsync(r => r.Year == from.Year && r.Month == from.Month);
        return Build($"Monthly report, {from:MMMM yyyy}", c =>
        {
            Tiles(c, [("Tasks completed", $"{facts.Completed.Count}"), ("Due tasks completed", $"{facts.DueDone} of {facts.DueTotal}"), ("Time on completed tasks", Fmt.Minutes(facts.MinutesDone)), ("Tasks postponed", $"{facts.Postponed.Count}")]);
            Bars(c, "Goal progress", facts.Goals.Select(g => (g.Title, g.Progress, $"{g.Progress}%")).ToList(), "No active goals in this period.");
            Table(c, "Completed tasks", ["Task", "Goal", "Completed"], facts.Completed.Select(t => new[] { t.Title, t.GoalTitle ?? "", Fmt.Day(t.CompletedOn!.Value) }).ToList(), "No task was completed.");
            Bars(c, "Habit consistency", Rows(a.Habits), "No habit was planned.");
            Finance(c, a);
            if (review != null)
            {
                Text(c, "Achievements", review.Achievements); Text(c, "Unfinished objectives", review.UnfinishedObjectives); Text(c, "Lessons learned", review.LessonsLearned);
                Text(c, "Personal notes", review.Notes); Text(c, "Next month's priorities", review.NextPriorities);
            }
        });
    }

    public async Task<byte[]> AnnualAsync(int year)
    {
        DateOnly from = new(year, 1, 1), to = new(year, 12, 31);
        var facts = await analytics.FactsAsync(from, to);
        var a = await analytics.RangeAsync(from, to);
        var petals = await analytics.PetalsAsync(year);
        var plan = await db.YearPlans.AsNoTracking().FirstOrDefaultAsync(p => p.Year == year);
        return Build($"Annual report, {year}", c =>
        {
            if (!string.IsNullOrWhiteSpace(plan?.Theme)) Text(c, "Theme of the year", plan.Theme);
            Tiles(c, [("Goals reached", $"{facts.GoalsCompleted.Count}"), ("Tasks completed", $"{a.CompletedTasks}"), ("Completion rate", a.DueTotal == 0 ? "No data" : $"{Fmt.Percent(a.DueDone, a.DueTotal)}%"), ("Time on completed tasks", Fmt.Minutes(a.MinutesDone))]);
            Bars(c, "Completed share of the tasks due each month", petals.Where(p => p.Total > 0).Select(p => (new DateOnly(year, p.Month, 1).ToString("MMMM"), p.Percent, $"{p.Done} of {p.Total}")).ToList(), "No task was due this year.");
            Bars(c, "Goal progress", facts.Goals.Select(g => (g.Title, g.Progress, $"{g.Progress}%")).ToList(), "No goals in this period.");
            Bars(c, "Habit consistency", Rows(a.Habits), "No habit was planned.");
            Finance(c, a);
        });
    }

    public async Task<byte[]> GoalsAsync()
    {
        var list = (await goals.WithSteps().AsNoTracking().Where(g => g.Status != GoalStatus.Archived).OrderBy(g => g.TargetDate).ToListAsync()).OrderBy(g => g.Status).ToList();
        return Build("Goal progress report", c =>
        {
            var active = list.Where(g => g.Status == GoalStatus.Active).ToList();
            Tiles(c, [("Goals", $"{list.Count}"), ("Active", $"{active.Count}"), ("Completed", $"{list.Count(g => g.Status == GoalStatus.Completed)}"), ("Average progress, active", active.Count == 0 ? "No data" : $"{Math.Round(active.Average(GoalProgress.Percent))}%")]);
            if (list.Count == 0) c.Item().Text("You have no goals yet.").FontColor(Muted);
            foreach (var g in list)
            {
                var (done, total) = GoalProgress.Steps(g);
                var percent = GoalProgress.Percent(g);
                var how = g.ProgressMode == ProgressMode.Measured ? $"{g.CurrentValue ?? 0:0.##} of {g.TargetValue:0.##} {g.Unit}" : $"{done} of {Fmt.Plural(total, "step")}";
                Bars(c, g.Title, [($"{g.Status.Label()}, target {Fmt.DayYear(g.TargetDate)}, {how}", percent, $"{percent}%")], "");
                if (!string.IsNullOrWhiteSpace(g.ExpectedResult)) c.Item().Text($"Expected result: {g.ExpectedResult}").FontColor(Muted);
                foreach (var m in g.Milestones.OrderBy(m => m.DueDate ?? DateOnly.MaxValue).ThenBy(m => m.SortOrder))
                    c.Item().PaddingLeft(10).Text($"{(m.IsDone ? "Done" : "Open")}: {m.Title}{(m.DueDate is { } d ? $" ({Fmt.DayYear(d)})" : "")}");
            }
        });
    }

    private static List<(string, int, string)> Rows(ChartVm c) => c.Labels.Zip(c.Series[0].Values, (l, v) => (l, (int)v, $"{v:0}%")).ToList();

    private byte[] Build(string title, Action<ColumnDescriptor> body) => Document.Create(d => d.Page(p =>
    {
        p.Size(PageSizes.A4);
        p.Margin(42);
        p.DefaultTextStyle(t => t.FontSize(10).FontColor(Ink));
        p.Header().PaddingBottom(14).BorderBottom(1).BorderColor(Line).PaddingBottom(10).Row(r =>
        {
            r.RelativeItem().Column(c =>
            {
                c.Item().Text(title).FontSize(20).SemiBold().FontColor(Forest);
                c.Item().Text($"{user.DisplayName}, generated {Fmt.DayYear(user.Today)}").FontColor(Muted);
                if (user.IsDemo) c.Item().PaddingTop(4).Text("Demonstration account: the data in this report is sample data.").SemiBold().FontColor("#8A5A14");
            });
            r.ConstantItem(90).AlignRight().Text("BloomYear").SemiBold().FontColor(Sage);
        });
        p.Content().Column(c => { c.Spacing(8); body(c); });
        p.Footer().AlignCenter().Text(t => { t.CurrentPageNumber(); t.Span(" / "); t.TotalPages(); });
    })).GeneratePdf();

    /// <summary>A title kept together with the start of its content, so it never stands alone at the bottom of a page.</summary>
    private static void Section(ColumnDescriptor parent, string title, Action<ColumnDescriptor> body) => parent.Item().EnsureSpace(110).Column(c =>
    {
        c.Spacing(8);
        c.Item().PaddingTop(10).Text(title).FontSize(13).SemiBold().FontColor(Forest);
        body(c);
    });

    private static void Tiles(ColumnDescriptor c, (string Label, string Value)[] tiles) => c.Item().Row(r =>
    {
        r.Spacing(8);
        foreach (var (label, value) in tiles)
            r.RelativeItem().Background(Cream).Padding(10).Column(x => { x.Item().Text(value).FontSize(16).SemiBold().FontColor(Forest); x.Item().Text(label).FontSize(8.5f).FontColor(Muted); });
    });

    private static void Bars(ColumnDescriptor parent, string title, List<(string Label, int Percent, string Value)> rows, string empty)
    {
        Section(parent, title, c =>
        {
            if (rows.Count == 0) c.Item().Text(empty).FontColor(Muted);
            foreach (var (label, percent, value) in rows)
                c.Item().Row(r =>
                {
                    r.Spacing(10);
                    r.RelativeItem(5).Text(label);
                    r.RelativeItem(5).AlignMiddle().Height(7).Background("#E9E6DB").Row(b =>
                    {
                        var p = Math.Clamp(percent, 0, 100);
                        if (p > 0) b.RelativeItem(p).Background("#1F7A4D");
                        if (p < 100) b.RelativeItem(100 - p);
                    });
                    r.ConstantItem(60).AlignRight().Text(value);
                });
        });
    }

    private static void Table(ColumnDescriptor parent, string title, string[] head, List<string[]> rows, string empty)
    {
        Section(parent, title, c =>
        {
            if (rows.Count == 0) { c.Item().Text(empty).FontColor(Muted); return; }
            c.Item().Table(t =>
            {
                t.ColumnsDefinition(d => { for (var i = 0; i < head.Length; i++) d.RelativeColumn(i == 0 ? 3 : 2); });
                t.Header(h => { foreach (var x in head) h.Cell().BorderBottom(1).BorderColor(Sage).PaddingVertical(3).Text(x).SemiBold(); });
                foreach (var cell in rows.SelectMany(r => r)) t.Cell().BorderBottom(0.5f).BorderColor(Line).PaddingVertical(3).PaddingRight(6).Text(cell);
            });
        });
    }

    private static void Finance(ColumnDescriptor parent, AnalyticsVm a)
    {
        Section(parent, "Finance", c =>
        {
            if (a.Income == 0 && a.Expenses == 0) { c.Item().Text("No income or expense was recorded.").FontColor(Muted); return; }
            c.Item().Text($"Income {Money.Format(a.Income, a.Currency)}, expenses {Money.Format(a.Expenses, a.Currency)}, balance {Money.Format(a.Income - a.Expenses, a.Currency)}");
            if (a.Expenses > 0)
                Table(c, "Spending by category", ["Category", "Spent", "Share"], a.Spending.Labels.Zip(a.Spending.Series[0].Values, (l, v) => new[] { l, Money.Format(v, a.Currency), $"{Math.Round(100 * v / a.Expenses)}%" }).ToList(), "");
        });
    }

    private static void Text(ColumnDescriptor parent, string title, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        Section(parent, title, c =>
        {
            c.Item().Text(text);
        });
    }
}
