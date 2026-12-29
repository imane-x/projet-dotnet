using System.Globalization;
using System.Text.RegularExpressions;
using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Models.ViewModels;

namespace BloomYear.Services;

public enum PlanKind { Programming, Language, Skill, Fitness, Saving, Reading, Career, Generic }
public enum Level { Beginner, Intermediate, Advanced }
public record Phase(string Title, double Weight, string[] Tasks);
/// <summary>What the guided conversation knows so far. Step is the question that was asked last.</summary>
public class GuideState
{
    public string Step { get; set; } = "";
    public string Topic { get; set; } = "";
    public PlanKind Kind { get; set; }
    public Level? Level { get; set; }
    public decimal? Hours { get; set; }
    public DateOnly? Target { get; set; }
    public decimal? Amount { get; set; }
    public int? GoalId { get; set; }
}

/// <summary>
/// Pure text rules of the assistant: patterns, dates, numbers and plan templates. No artificial intelligence is involved,
/// and the interface says so.
/// </summary>
public static partial class AssistantRules
{
    private const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static bool Has(string text, string pattern) => Regex.IsMatch(text, pattern, O);

    // ---- understanding ----
    private static readonly HashSet<string> Filler = ("a an the be become get feel do have make live my me myself more much very in to of and " +
        "better happier happy successful success productive organised organized good great best healthy improve change new nice something things thing life lifestyle person habits everything").Split(' ').ToHashSet();
    /// <summary>A goal made only of general words says nothing that could be planned.</summary>
    public static bool IsVague(string topic) => topic.Trim().Length < 3 || topic.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).All(Filler.Contains);

    public static PlanKind Classify(string text)
    {
        if (Has(text, @"\b(java|javascript|typescript|python|c#|\.net|asp\.net|php|sql|html|css|react|angular|kotlin|swift|rust|programming|coding|to code|web development|git)(?!\w)")) return PlanKind.Programming;
        if (Has(text, @"\b(english|french|spanish|arabic|german|italian|chinese|mandarin|japanese|korean|portuguese|russian|turkish|dutch|language)\b")) return PlanKind.Language;
        if (Has(text, @"\b(save|saving|savings|emergency fund|put aside)\b")) return PlanKind.Saving;
        if (Has(text, @"\b(run|running|marathon|5k|10k|weight|fit|fitness|gym|exercise|workout|swim|swimming|muscle|sport)\b")) return PlanKind.Fitness;
        if (Has(text, @"\b(read|reading|books?)\b")) return PlanKind.Reading;
        if (Has(text, @"\b(job|career|promotion|internship|cv|resume|interview|freelanc\w*)\b")) return PlanKind.Career;
        if (Has(text, @"\b(learn|study|master|improve|practi[cs]e|course|exam|certificat\w*|get better at)\b")) return PlanKind.Skill;
        return PlanKind.Generic;
    }

    public static bool IsGoalWish(string text) => Has(text, @"\b(i want to|i'd like to|i would like to|i need to|i wish to|my goal is|i hope to|help me (to )?(learn|save|read|get|become|start|improve|find|run)|learn|new goal)\b");

    /// <summary>"I want to learn Java, but I don't know where to start" gives "learn Java".</summary>
    public static string Topic(string text)
    {
        var t = Regex.Replace(text.Trim(), @"\s+", " ");
        t = Regex.Replace(t, @"^.*?\b(i want to|i'd like to|i would like to|i need to|i wish to|i hope to|my goal is( to)?|help me( to)?|new goal:?)\b\s*", "", O);
        t = Regex.Split(t, @"\s*(?:[,.;!?](?:\s|$)|\bbut\b|\bbecause\b|\bso that\b|\bhowever\b)", O)[0];
        t = Regex.Replace(t, @"\s*\b(in|within|by|before|for|over)\s+(the\s+)?(next\s+|end of\s+)?(\d+|one|two|three|four|five|six|a|an|this|january|february|march|april|may|june|july|august|september|october|november|december|year|20\d\d)\b.*$", "", O);
        t = Regex.Replace(t, @"\s*\b\d+([.,]\d+)?\s*(h|hours?|min|minutes)\b.*$", "", O);
        t = t.Trim(' ', '.', ',', '"', '!', '?', ':');
        return t.Length > 100 ? t[..100].Trim() : t;
    }

    public static Level? ParseLevel(string text) =>
        Has(text, @"\b(beginner|begin|beginning|from scratch|zero|nothing|none|never|new to|no experience|don't know where to start|do not know where to start|not at all)\b") ? Services.Level.Beginner
        : Has(text, @"\b(intermediate|some|basics?|a little|a bit|medium)\b") ? Services.Level.Intermediate
        : Has(text, @"\b(advanced|expert|experienced|fluent|confident)\b") ? Services.Level.Advanced : null;

    /// <summary>Hours per week. A bare number is only accepted when the question about time was just asked.</summary>
    public static decimal? ParseWeeklyHours(string text, bool bare)
    {
        var m = Regex.Match(text, @"(?<n>\d+(?:[.,]\d+)?)\s*(?<u>hours?|hrs?|h|minutes?|mins?|min)\b(?<r>.{0,25})", O);
        decimal value;
        if (m.Success)
        {
            value = decimal.Parse(m.Groups["n"].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
            if (m.Groups["u"].Value.StartsWith("m", StringComparison.OrdinalIgnoreCase)) value /= 60;
            if (Has(m.Groups["r"].Value, @"^\s*(per|a|each|every|/)?\s*(day|daily)|every day")) value *= 7;
            else if (!bare && !Has(m.Groups["r"].Value, @"week")) return null;
        }
        else if (bare && Regex.Match(text, @"^\D*(?<n>\d+(?:[.,]\d+)?)\D*$") is { Success: true } b) value = decimal.Parse(b.Groups["n"].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
        else return null;
        return value is >= 0.25m and <= 80 ? Math.Round(value, 2) : null;
    }

    private static readonly string[] Months = ["january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december"];
    private static readonly Dictionary<string, int> Words = new() { ["a"] = 1, ["an"] = 1, ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["nine"] = 9, ["twelve"] = 12 };

    /// <summary>Understands "in 3 months", "by June", "June 2027", "15 June 2027", "2027-06-15", "15/06/2027", "end of the year". Only future dates.</summary>
    public static DateOnly? ParseTarget(string text, DateOnly today)
    {
        DateOnly? d = null;
        try
        {
            if (Regex.Match(text, @"\b(20\d\d)-(\d{1,2})-(\d{1,2})\b") is { Success: true } iso) d = new(I(iso, 1), I(iso, 2), I(iso, 3));
            else if (Regex.Match(text, @"\b(\d{1,2})[/.](\d{1,2})[/.](20\d\d)\b") is { Success: true } eu) d = new(I(eu, 3), I(eu, 2), I(eu, 1));
            else if (Regex.Match(text, @"\b(\d+|a|an|one|two|three|four|five|six|nine|twelve)\s*(week|month|year)s?\b", O) is { Success: true } rel
                     && !Has(text[..rel.Index], @"(hours?|h|minutes?|min|times|per|/)\s*$"))
            {
                var n = int.TryParse(rel.Groups[1].Value, out var x) ? x : Words[rel.Groups[1].Value.ToLowerInvariant()];
                if (n <= 260) d = rel.Groups[2].Value.ToLowerInvariant() switch { "week" => today.AddDays(7 * n), "month" => today.AddMonths(n), _ => today.AddYears(n) };
            }
            else if (Has(text, @"end of (the|this) year")) d = new(today.Year, 12, 31);
            else if (Has(text, @"next year")) d = new(today.Year + 1, 12, 31);
            else if (Regex.Match(text, $@"\b(?:(\d{{1,2}})(?:st|nd|rd|th)?\s+(?:of\s+)?)?({string.Join('|', Months)})\b(?:\s+(\d{{1,2}})(?!\d)(?:st|nd|rd|th)?)?,?(?:\s+(20\d\d))?", O) is { Success: true } named)
            {
                var month = Array.IndexOf(Months, named.Groups[2].Value.ToLowerInvariant()) + 1;
                var day = named.Groups[1].Success ? I(named, 1) : named.Groups[3].Success ? I(named, 3) : 0;
                var year = named.Groups[4].Success ? I(named, 4) : today.Year;
                DateOnly Make(int y) => day == 0 ? new DateOnly(y, month, 1).MonthEnd() : new(y, month, day);
                d = Make(year);
                if (d <= today && !named.Groups[4].Success) d = Make(year + 1);
            }
        }
        catch (ArgumentOutOfRangeException) { return null; } // e.g. 31 February
        return d > today && d <= today.AddYears(5) ? d : null;
        static int I(Match m, int g) => int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture);
    }

    public static decimal? ParseAmount(string text) =>
        Regex.Match(text, @"(?<![\d.,])(\d{1,3}(?:[ ,]\d{3})+|\d+)(?!\d)(?:\.\d+)?\s*(?!\s*(?:h|hours?|min|minutes?|weeks?|months?|years?|days?)\b)", O) is { Success: true } m
        && decimal.TryParse(m.Groups[1].Value.Replace(",", "").Replace(" ", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v > 0 && v <= 999999999 ? v : null;

    // ---- planning ----
    public static LifeCategory CategoryOf(PlanKind k) => k switch
    {
        PlanKind.Programming or PlanKind.Language or PlanKind.Skill => LifeCategory.Education, PlanKind.Fitness => LifeCategory.Health, PlanKind.Saving => LifeCategory.Finance,
        PlanKind.Reading => LifeCategory.Hobbies, PlanKind.Career => LifeCategory.Career, _ => LifeCategory.PersonalDevelopment
    };
    public static bool AsksLevel(PlanKind k) => k is PlanKind.Programming or PlanKind.Language or PlanKind.Skill or PlanKind.Fitness;

    /// <summary>The subject without its verb: "learn Java" gives "Java".</summary>
    public static string Subject(string topic) => Regex.Replace(topic, @"^(learn|study|master|improve|practi[cs]e|get better at|start)\s+(to\s+|how to\s+|my\s+)?", "", O) is { Length: > 1 } s ? s : topic;

    public static string ExpectedResult(PlanKind k, string topic, decimal? amount, string currency) => k switch
    {
        PlanKind.Programming => $"Build and publish one complete project with {Subject(topic)}, without following a tutorial",
        PlanKind.Language => $"Hold a 15-minute conversation in {Subject(topic)} without switching language",
        PlanKind.Skill => $"Finish one piece of work that proves my level in {Subject(topic)}, and show it to someone",
        PlanKind.Fitness => "Complete the final test session, and train at least 3 times a week until then",
        PlanKind.Saving => amount is > 0 and var a ? $"Have {Money.Format(a, currency)} set aside by the target date" : "Reach the chosen amount by the target date",
        PlanKind.Reading => "Finish the books on my list and write three lines about each",
        PlanKind.Career => "Send 10 targeted applications and obtain at least 2 interviews",
        _ => "Write here the result that proves the goal is reached"
    };

    public static Phase[] Phases(PlanKind k, string topic, Level? level)
    {
        var s = Subject(topic);
        Phase[] all = k switch
        {
            PlanKind.Programming => [
                new("Set up and learn the basic syntax", 1, ["Install the tools and run a first program", "Study variables, conditions and loops", "Solve 10 short exercises"]),
                new("Structure a program", 1.2, ["Study functions, objects and collections", "Rewrite earlier exercises with a clean structure", "Read and explain one small open-source program"]),
                new("Work with real data", 1.2, ["Handle files, errors and a database", "Write automated tests for one module", "Build a small command-line tool"]),
                new("Build a complete project", 1.6, [$"Choose a {s} project and list its features", "Build the first working version", "Fix the main problems and publish it"])],
            PlanKind.Language => [
                new("Sounds and first 300 words", 1, ["Learn the pronunciation rules", "Learn 300 frequent words", "Introduce yourself aloud and record it"]),
                new("Everyday sentences", 1.2, ["Practise present and past tenses", "Listen to short dialogues and repeat them", "Write a short text each week"]),
                new("Understand native speakers", 1.2, ["Watch a series with subtitles in the language", "Read one short article a week", "Learn 500 more words"]),
                new("Hold conversations", 1.4, ["Find a conversation partner", "Have five 15-minute conversations", "Record a final conversation and note what to improve"])],
            PlanKind.Skill => [
                new("Learn the foundations", 1, [$"Choose one main course or book about {s}", "Study the core ideas and take notes", "Do the first practical exercises"]),
                new("Practise regularly", 1.3, ["Complete a series of guided exercises", "Identify the weak points and repeat them", "Ask someone for feedback"]),
                new("Produce something of my own", 1.4, ["Choose a small personal project", "Complete the first version", "Improve it and show it"])],
            PlanKind.Fitness => [
                new("Start safely", 1, ["Choose the training days and prepare the equipment", "Do a first test session and note the result", "Complete two easy weeks"]),
                new("Build a routine", 1.3, ["Train three times a week", "Increase duration or load a little every week", "Repeat the test session and compare"]),
                new("Reach the target", 1.3, ["Follow the most demanding block", "Reduce the load in the last week", "Complete the final test session"])],
            PlanKind.Saving => [
                new("Know where the money goes", 1, ["Record all expenses for two weeks", "Set a budget for each category", "List three expenses to reduce"]),
                new("Make saving automatic", 1, ["Open or choose a separate savings account", "Schedule a transfer right after payday", "Cancel unused subscriptions"]),
                new("Keep the pace and adjust", 1, ["Compare savings with the plan", "Adjust the budgets", "Check that the full amount is reached"])],
            PlanKind.Reading => [
                new("Prepare", 0.6, ["List the books and get the first two", "Choose a fixed reading moment"]),
                new("Read the first half", 1.5, ["Finish the first book", "Write three lines about each book", "Read the next books on the list"]),
                new("Read the second half", 1.5, ["Review the list and replace books that do not appeal", "Finish the remaining books", "Write a short summary of the best one"])],
            PlanKind.Career => [
                new("Define the target", 1, ["Describe the role and list the skills it requires", "Compare them with my own skills", "Talk to two people in that role"]),
                new("Prepare the application", 1.2, ["Rewrite the CV for that role", "Prepare a model cover letter", "Update the online profile"]),
                new("Apply and practise", 1.4, ["Send 10 targeted applications", "Practise the usual interview questions aloud", "Follow up after one week"])],
            _ => [
                new("Clarify and prepare", 1, ["Write down what finished looks like", "List what is needed: people, tools, money", "Identify the main obstacle and a way around it"]),
                new("Produce a first version", 1.5, ["Do the most uncertain part first", "Complete a first version", "Ask for feedback"]),
                new("Finish", 1.2, ["Correct what the feedback showed", "Complete the remaining work", "Check the result against the goal"])]
        };
        var skip = AsksLevel(k) && all.Length > 2 ? level switch { Services.Level.Intermediate => 1, Services.Level.Advanced => Math.Min(2, all.Length - 2), _ => 0 } : 0;
        return all[skip..];
    }

    /// <summary>
    /// Spreads the phases between start and target in proportion to their weight, and the weekly hours over their tasks.
    /// </summary>
    public static List<ProposedMilestone> Spread(Phase[] phases, DateOnly start, DateOnly target, decimal weeklyHours)
    {
        var days = target.DayNumber - start.DayNumber;
        var total = phases.Sum(p => p.Weight);
        var result = new List<ProposedMilestone>();
        double passed = 0;
        foreach (var p in phases)
        {
            var from = start.AddDays((int)(days * passed / total));
            passed += p.Weight;
            var to = p == phases[^1] ? target : start.AddDays((int)(days * passed / total));
            var minutes = (double)weeklyHours * 60 * (to.DayNumber - from.DayNumber) / 7 / p.Tasks.Length;
            var each = (int)Math.Clamp(Math.Round(minutes / 15) * 15, 15, 6000);
            result.Add(new()
            {
                Title = p.Title, DueDate = to, Tasks = p.Tasks.Select((t, i) => new ProposedTask
                { Title = t, Minutes = each, DueDate = i == p.Tasks.Length - 1 ? to : from.AddDays((to.DayNumber - from.DayNumber) * (i + 1) / p.Tasks.Length) }).ToList()
            });
        }
        return result;
    }
}
