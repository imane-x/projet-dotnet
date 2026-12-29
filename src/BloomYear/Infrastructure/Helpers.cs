using System.ComponentModel.DataAnnotations;
using System.Reflection;

namespace BloomYear.Infrastructure;

/// <summary>A business rule was broken; the message is written for the user. Field names the form field, if any.</summary>
public class RuleException(string message, string field = "") : Exception(message) { public string Field { get; } = field; }

public static class Fmt
{
    public static string Label(this Enum e) =>
        e.GetType().GetField(e.ToString())?.GetCustomAttribute<DisplayAttribute>()?.Name ?? e.ToString();

    public static string Minutes(int m) => m < 0 ? "-" + Minutes(-m) : m < 60 ? $"{m} min" : m % 60 == 0 ? $"{m / 60} h" : $"{m / 60} h {m % 60:00}";
    public static string Day(DateOnly d) => d.ToString("ddd d MMM");
    public static string DayYear(DateOnly d) => d.ToString("d MMM yyyy");
    public static string Plural(int n, string one, string? many = null) => $"{n} {(n == 1 ? one : many ?? one + "s")}";

    public static string Relative(DateOnly d, DateOnly today) => (d.DayNumber - today.DayNumber) switch
    {
        0 => "Today", 1 => "Tomorrow", -1 => "Yesterday",
        < -1 and var n => $"{-n} days ago",
        <= 6 and var _ => d.ToString("dddd"),
        _ => d.Year == today.Year ? Day(d) : DayYear(d)
    };
    public static int Percent(int part, int whole) => whole == 0 ? 0 : (int)Math.Round(100.0 * part / whole);
}

public static class Dates
{
    /// <summary>Weeks start on Monday throughout the application.</summary>
    public static DateOnly Monday(this DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));
    public static DateOnly MonthStart(this DateOnly d) => new(d.Year, d.Month, 1);
    public static DateOnly MonthEnd(this DateOnly d) => d.MonthStart().AddMonths(1).AddDays(-1);
    public static DateTime At(this DateOnly d, TimeOnly t) => d.ToDateTime(t);
    public static DateTime Midnight(this DateOnly d) => d.ToDateTime(TimeOnly.MinValue);
    public static IEnumerable<DateOnly> To(this DateOnly from, DateOnly to) { for (var d = from; d <= to; d = d.AddDays(1)) yield return d; }
}

public static class Money
{
    public static readonly string[] Currencies = ["EUR", "USD", "GBP", "CAD", "CHF", "MAD", "DZD", "TND", "XOF", "XAF", "JPY", "INR", "BRL", "AUD"];
    public static string Format(decimal v, string currency) => (v < 0 ? "-" : "") + (currency switch
    {
        "EUR" => $"€{Math.Abs(v):#,0.00}", "USD" => $"${Math.Abs(v):#,0.00}", "GBP" => $"£{Math.Abs(v):#,0.00}", _ => $"{Math.Abs(v):#,0.00} {currency}"
    });
}

public static class TimeZones
{
    /// <summary>Browsers report IANA names; the operating system's own list decides what is stored, so the settings list can preselect it.</summary>
    public static string Canonical(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || !TimeZoneInfo.TryFindSystemTimeZoneById(id, out var z)) return "UTC";
        return OperatingSystem.IsWindows() && TimeZoneInfo.TryConvertIanaIdToWindowsId(z.Id, out var win) ? win : z.Id;
    }
}
