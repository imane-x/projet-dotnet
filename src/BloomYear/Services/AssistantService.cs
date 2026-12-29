using System.Text.Json;
using System.Text.RegularExpressions;
using BloomYear.Data;
using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace BloomYear.Services;

/// <summary>
/// Rule-based assistant. It recognises a limited set of requests, asks for what is missing (level, weekly time, target date)
/// and produces an editable proposal. Nothing is created until the user accepts it.
/// </summary>
public class AssistantService(BloomDbContext db, CurrentUser user, GoalService goals, PlanningService planning, AnalyticsService analytics)
{
    public const string PlanWeek = "Plan my week", Overloaded = "Is my week realistic?", Reschedule = "What should I reschedule?", Summary = "Summarise my week", Break = "Break down a goal", NewGoal = "Help me define a goal";
    public static readonly string[] QuickPrompts = [NewGoal, Break, PlanWeek, Overloaded, Reschedule, Summary];
    private const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private record Reply(string Text, GuideState? State = null, ProposalForm? Proposal = null, params string[] Choices);
    private record Stored(GuideState? State, string[] Choices);

    public async Task<AssistantVm> ConversationAsync()
    {
        var rows = (await db.ChatMessages.AsNoTracking().OrderByDescending(m => m.Id).Take(60).ToListAsync()).OrderBy(m => m.Id).ToList();
        var last = rows.LastOrDefault();
        return new(rows.Select(m => new ChatRow(m.Id, m.FromUser, m.Text, m.ProposalJson is null ? null : JsonSerializer.Deserialize<ProposalForm>(m.ProposalJson), m.ProposalStatus, m.CreatedGoalId,
            m == last && !m.FromUser ? Read(m)?.Choices.ToList() ?? [] : [])).ToList(), last is { FromUser: false } && Read(last)?.State != null);
    }
    private static Stored? Read(ChatMessage m) => m.StateJson is null ? null : JsonSerializer.Deserialize<Stored>(m.StateJson);

    public async Task SendAsync(string? text)
    {
        text = text?.Trim() ?? "";
        if (text.Length == 0) throw new RuleException("Write a message first.");
        if (text.Length > 1000) throw new RuleException("Keep your message under 1,000 characters.");
        var last = await db.ChatMessages.AsNoTracking().OrderByDescending(m => m.Id).FirstOrDefaultAsync();
        var state = last is { FromUser: false } ? Read(last)?.State : null;
        Reply reply;
        try { reply = await AnswerAsync(text, state); }
        catch (RuleException ex) { reply = new(ex.Message); }
        db.ChatMessages.Add(new() { FromUser = true, Text = text });
        await db.SaveChangesAsync(); // saved first so that the order of the identifiers is the order of the conversation
        db.ChatMessages.Add(new()
        {
            Text = reply.Text, StateJson = reply.State is null && reply.Choices.Length == 0 ? null : JsonSerializer.Serialize(new Stored(reply.State, reply.Choices)),
            ProposalJson = reply.Proposal is null ? null : JsonSerializer.Serialize(reply.Proposal), ProposalStatus = reply.Proposal is null ? ProposalStatus.None : ProposalStatus.Pending
        });
        await db.SaveChangesAsync();
    }

    public Task ClearAsync() => db.ChatMessages.ExecuteDeleteAsync();

    private async Task<Reply> AnswerAsync(string text, GuideState? state)
    {
        bool Is(string pattern) => Regex.IsMatch(text, pattern, O);
        if (Is(@"^\s*(cancel|stop|never ?mind|forget it)\b")) return new(state is null ? "There is nothing to cancel. What would you like to do?" : "Cancelled. Nothing was created. What would you like to do next?", Choices: QuickPrompts);
        if (state != null && !QuickPrompts.Contains(text, StringComparer.OrdinalIgnoreCase)) return await ContinueAsync(state, text);

        if (Is(@"\b(what|which).*(reschedule|postpone|move)|^\s*(reschedule|postpone)\b")) return await RescheduleAsync();
        if (Is(@"\b(plan|organi[sz]e|schedule)\s+(out\s+)?my\s+(week|schedule|days?|tasks)|\bplan (the|this) week")) return await PlanWeekAsync();
        if (Is(@"\b(overload\w*|too much|realistic|enough time|overwhelm\w*|reality check)\b")) return await RealityAsync();
        if (Is(@"\b(summar\w+|how (was|is) my week|my progress|how am i doing|what did i (do|achieve))\b")) return await SummaryAsync();
        if (Is(@"\b(break|split|divide)\b|\bsteps for\b")) return await BreakDownAsync(text);
        if (text.Equals(NewGoal, StringComparison.OrdinalIgnoreCase)) return new("What do you want to achieve? A few words are enough, for example \"learn Java\", \"save 3000\" or \"run 10 km\".", new() { Step = "topic" });
        if (AssistantRules.IsGoalWish(text) || AssistantRules.Classify(text) != PlanKind.Generic) return await ContinueAsync(new() { Step = "topic" }, text);
        if (Is(@"^\s*(hi|hello|hey|good (morning|evening)|bonjour|salut)\b")) return new($"Hello {user.DisplayName}. I can turn a goal into a plan, or look at your week. Where shall we start?", Choices: QuickPrompts);
        return new("I follow fixed rules, so I only understand certain requests. I can define a goal and its steps, break down an existing goal, propose a schedule for your week, check whether it is realistic, suggest what to move, and summarise your progress. Try one of these, or start with \"I want to\".", Choices: QuickPrompts);
    }

    // ---- guided goal ----
    private async Task<Reply> ContinueAsync(GuideState s, string text)
    {
        var today = user.Today;
        var step = s.Step;
        if (step == "pickGoal")
        {
            var match = await FindGoalAsync(text);
            return match is null ? new("I did not find that goal. Choose one of your open goals, or write \"cancel\".", s, Choices: await GoalTitlesAsync()) : await ForGoalAsync(match);
        }
        if (step is "topic" or "clarify")
        {
            var topic = AssistantRules.Topic(text);
            if (AssistantRules.IsVague(topic))
                return new("That is a good direction, but too broad to plan. If it worked, what would you be able to do, or have, that you cannot today? For example \"learn to cook 10 dishes\" or \"save 2000\".", new() { Step = "clarify" });
            s.Topic = topic;
            s.Kind = AssistantRules.Classify(topic) is var k && k == PlanKind.Generic ? AssistantRules.Classify(text) : k;
            if (s.Kind == PlanKind.Saving) s.Amount = AssistantRules.ParseAmount(topic);
        }
        // Take everything the message already contains; a bare answer only counts for the question that was asked.
        s.Level ??= AssistantRules.ParseLevel(text);
        s.Target ??= AssistantRules.ParseTarget(text, today);
        s.Hours ??= AssistantRules.ParseWeeklyHours(text, step == "hours");
        if (step == "amount") s.Amount ??= AssistantRules.ParseAmount(text);

        string Again(string question, string hint) => question == step ? $"I did not understand that. {hint}" : hint;
        Reply Ask(string next, string hint, params string[] choices)
        {
            var intro = step is "topic" or "clarify" ? $"Let's plan \"{Capital(s.Topic)}\". " : "";
            var message = intro + Again(next, hint);
            s.Step = next;
            return new(message, s, Choices: choices);
        }
        if (s.Kind == PlanKind.Saving && s.Amount is null) return Ask("amount", "How much do you want to save in total? A number is enough.");
        if (AssistantRules.AsksLevel(s.Kind) && s.Level is null) return Ask("level", $"What is your current level in {AssistantRules.Subject(s.Topic)}?", "Beginner", "Intermediate", "Advanced");
        if (s.Hours is null) return Ask("hours", "How much time can you give it each week? For example \"4 hours a week\" or \"30 minutes a day\".", "2 hours a week", "5 hours a week", "30 minutes a day");
        if (s.Target is null) return Ask("date", "When do you want to reach it? For example \"in 3 months\", \"by June\" or a date such as 2027-06-30.", "In 6 weeks", "In 3 months", "In 6 months");
        return await ProposeAsync(s);
    }

    private static string Capital(string t) => t.Length == 0 ? t : char.ToUpper(t[0]) + t[1..];

    private async Task<Reply> ProposeAsync(GuideState s)
    {
        var today = user.Today;
        var phases = AssistantRules.Phases(s.Kind, s.Topic, s.Level);
        var target = s.Target!.Value;
        // Very short deadlines cannot hold a separate milestone per phase.
        if (target.DayNumber - today.DayNumber < phases.Length * 3) phases = [new("Reach the goal", 1, phases.Select(p => p.Tasks[^1]).ToArray())];
        var p = new ProposalForm
        {
            GoalId = s.GoalId, Title = Capital(s.Topic), Category = AssistantRules.CategoryOf(s.Kind), WeeklyHours = s.Hours!.Value, StartDate = today, TargetDate = target,
            ExpectedResult = AssistantRules.ExpectedResult(s.Kind, s.Topic, s.Amount, user.Currency), Milestones = AssistantRules.Spread(phases, today, target, s.Hours.Value)
        };
        var weekly = (await db.Availability.AsNoTracking().ToListAsync()).Sum(a => (decimal)(a.End - a.Start).TotalHours);
        var weeks = Math.Max(1, (target.DayNumber - today.DayNumber) / 7);
        var note = weekly > 0 && s.Hours > weekly ? $" Note that you plan {s.Hours:0.##} hours a week, but your availability is only {weekly:0.##}." : "";
        return new($"Here is a plan based on a standard template: {Fmt.Plural(p.Milestones.Count, "milestone")} over {Fmt.Plural(weeks, "week")}, about {s.Hours * weeks:0.#} hours in total.{note} Change anything you like, untick what you do not need, then accept or reject it.", Proposal: p);
    }

    // ---- existing goals ----
    private Task<List<Goal>> OpenGoalsAsync() => db.Goals.AsNoTracking().Where(g => g.Status == GoalStatus.Active || g.Status == GoalStatus.Draft || g.Status == GoalStatus.Paused).OrderBy(g => g.TargetDate).ToListAsync();
    private async Task<string[]> GoalTitlesAsync() => (await OpenGoalsAsync()).Take(6).Select(g => g.Title).ToArray();
    private async Task<Goal?> FindGoalAsync(string text)
    {
        var list = await OpenGoalsAsync();
        return list.FirstOrDefault(g => text.Equals(g.Title, StringComparison.OrdinalIgnoreCase)) ?? list.OrderByDescending(g => g.Title.Length).FirstOrDefault(g => text.Contains(g.Title, StringComparison.OrdinalIgnoreCase));
    }
    private async Task<Reply> BreakDownAsync(string text)
    {
        if (await FindGoalAsync(text) is { } g) return await ForGoalAsync(g);
        var titles = await GoalTitlesAsync();
        return titles.Length == 0 ? new("You have no open goal yet. Tell me what you want to achieve and I will propose steps.", new() { Step = "topic" })
            : new("Which goal shall I break down?", new() { Step = "pickGoal" }, Choices: titles);
    }
    private async Task<Reply> ForGoalAsync(Goal g)
    {
        var s = new GuideState
        {
            GoalId = g.Id, Topic = g.Title, Kind = AssistantRules.Classify(g.Title), Hours = g.WeeklyHours > 0 ? g.WeeklyHours : null, Target = g.TargetDate > user.Today ? g.TargetDate : null,
            Level = Level.Beginner, Amount = g.TargetValue ?? 0
        };
        return await ContinueAsync(s, "");
    }

    // ---- week ----
    private async Task<Reply> PlanWeekAsync()
    {
        var (n, unplaced) = await planning.SuggestAsync(user.Today);
        if (n == 0 && unplaced.Count == 0) return new("There is nothing left to place this week: every task due soon already has a time slot or is completed.");
        var rest = unplaced.Count > 0 ? $" I found no time for {string.Join(", ", unplaced.Take(3).Select(u => $"\"{u.Title}\""))}." : "";
        return new($"I prepared {Fmt.Plural(n, "time slot")}, earliest deadlines and highest priorities first.{rest} Your schedule has not changed: accept, adjust or reject each proposal in the Planner (/Planner).", Choices: [Overloaded, Summary]);
    }
    private async Task<Reply> RealityAsync()
    {
        var r = await planning.RealityCheckAsync(user.Today);
        var points = r.Findings.Take(4).Select(f => $"\n- {f.Title}. {f.Detail}");
        return new(r.Verdict + string.Concat(points) + (r.Moves.Count > 0 ? "\nYou can accept or reject the suggested moves in Reality Check (/Planner/RealityCheck)." : ""), Choices: r.Moves.Count > 0 ? [Reschedule] : [PlanWeek]);
    }
    private async Task<Reply> RescheduleAsync()
    {
        var r = await planning.RealityCheckAsync(user.Today);
        if (!r.HasAvailability) return new("I need your weekly availability to answer that. Set it in the Planner (/Planner/Availability).");
        return r.Moves.Count == 0 ? new("Nothing needs to move. " + r.Verdict)
            : new("Moving these tasks would relieve your week:" + string.Concat(r.Moves.Select(m => $"\n- \"{m.Title}\" to {Fmt.Day(m.To)}. {m.Reason}")) + "\nNothing has changed yet. Accept or reject each move in Reality Check (/Planner/RealityCheck).");
    }
    private async Task<Reply> SummaryAsync()
    {
        var monday = user.Today.Monday();
        var f = await analytics.FactsAsync(monday, monday.AddDays(6));
        var lines = $"This week you completed {Fmt.Plural(f.Completed.Count, "task")} ({Fmt.Minutes(f.MinutesDone)}) and postponed {f.Postponed.Count}.";
        if (f.Completed.Count > 0) lines += string.Concat(f.Completed.Take(5).Select(t => $"\n- {t.Title}"));
        if (f.Unfinished.Count > 0) lines += $"\nStill open from this week: {string.Join(", ", f.Unfinished.Take(4).Select(t => t.Title))}.";
        if (f.Goals.Count > 0) lines += $"\nYour goals are at {f.GoalsProgress}% on average.";
        return new(lines + "\nYou can write your thoughts in the weekly review (/Reviews/Weekly).", Choices: [Overloaded, PlanWeek]);
    }

    // ---- decisions ----
    public async Task<int> AcceptAsync(int messageId, ProposalForm f)
    {
        var m = await PendingAsync(messageId);
        // The goal comes from the stored proposal, never from the submitted form.
        var original = JsonSerializer.Deserialize<ProposalForm>(m.ProposalJson!)!;
        Goal? goal;
        if (original.GoalId is { } id)
        {
            goal = await db.Goals.Include(g => g.Milestones).FirstOrDefaultAsync(g => g.Id == id) ?? throw new RuleException("This goal no longer exists.");
            if (string.IsNullOrWhiteSpace(goal.ExpectedResult)) goal.ExpectedResult = f.ExpectedResult?.Trim();
            if (goal.WeeklyHours == 0) goal.WeeklyHours = f.WeeklyHours;
        }
        else
        {
            goal = new()
            {
                Title = f.Title.Trim(), ExpectedResult = f.ExpectedResult?.Trim(), Category = f.Category, WeeklyHours = f.WeeklyHours, StartDate = f.StartDate, TargetDate = f.TargetDate,
                Status = GoalStatus.Active, YearPlan = await goals.YearPlanAsync(f.TargetDate.Year)
            };
            db.Goals.Add(goal);
        }
        var order = goal.Milestones.Count;
        foreach (var pm in f.Milestones.Where(x => x.Include))
        {
            var milestone = new GoalMilestone { Goal = goal, Title = pm.Title.Trim(), DueDate = pm.DueDate, SortOrder = ++order };
            db.Milestones.Add(milestone);
            foreach (var pt in pm.Tasks.Where(t => t.Include))
            {
                var task = new TaskItem { Goal = goal, Milestone = milestone, Title = pt.Title.Trim(), EstimatedMinutes = pt.Minutes, DueDate = pt.DueDate, Category = goal.Category, Priority = goal.Priority };
                db.Tasks.Add(task);
                db.TaskHistory.Add(new() { TaskItem = task, TaskTitle = task.Title, Action = TaskAction.Created, Detail = "Proposed by the assistant", OccurredOn = user.Today });
            }
        }
        m.ProposalStatus = ProposalStatus.Accepted;
        f.GoalId = original.GoalId;
        m.ProposalJson = JsonSerializer.Serialize(f);
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.SaveChangesAsync();
        m.CreatedGoalId = goal.Id;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return goal.Id;
    }

    public async Task RejectAsync(int messageId)
    {
        var m = await PendingAsync(messageId);
        m.ProposalStatus = ProposalStatus.Rejected;
        db.ChatMessages.Add(new() { Text = "Understood, nothing was created. Tell me what to change, or describe the goal in other words.", StateJson = JsonSerializer.Serialize(new Stored(null, [NewGoal, Break])) });
        await db.SaveChangesAsync();
    }
    private async Task<ChatMessage> PendingAsync(int id) =>
        await db.ChatMessages.FirstOrDefaultAsync(m => m.Id == id && m.ProposalStatus == ProposalStatus.Pending) ?? throw new RuleException("This plan was already accepted or rejected.");
}
