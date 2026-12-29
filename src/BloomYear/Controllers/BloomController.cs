using BloomYear.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace BloomYear.Controllers;

public abstract class BloomController : Controller
{
    protected void Success(string message) => TempData["success"] = message;

    protected IActionResult Back(string fallback) => LocalRedirect(RuleExceptionFilter.BackUrl(Request) ?? fallback);

    /// <summary>404 when the record does not exist or belongs to somebody else; both look the same from outside.</summary>
    protected IActionResult Done(bool found, string message, string fallback)
    {
        if (!found) return NotFound();
        Success(message);
        return Back(fallback);
    }

    /// <summary>Runs a form action; a broken rule is shown next to its field.</summary>
    protected async Task<bool> TryAsync(Func<Task> action)
    {
        if (!ModelState.IsValid) return false;
        try { await action(); return true; }
        catch (RuleException ex) { ModelState.AddModelError(ex.Field, ex.Message); return false; }
    }

    /// <summary>For small forms without a page of their own: the first validation message becomes the error.</summary>
    protected void RequireValid()
    {
        if (!ModelState.IsValid) throw new RuleException(ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).FirstOrDefault(m => m.Length > 0) ?? "Check the values you entered.");
    }
}
