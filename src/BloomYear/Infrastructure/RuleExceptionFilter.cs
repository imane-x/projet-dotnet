using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace BloomYear.Infrastructure;

/// <summary>
/// A broken business rule becomes a readable message: JSON for background requests, otherwise a message on the page the user came from.
/// Forms catch the exception themselves so that what was typed is kept.
/// </summary>
public class RuleExceptionFilter(ITempDataDictionaryFactory temp) : IExceptionFilter
{
    public void OnException(ExceptionContext c)
    {
        if (c.Exception is not RuleException ex) return;
        c.ExceptionHandled = true;
        if (c.HttpContext.Request.Headers.Accept.ToString().Contains("application/json")) { c.Result = new BadRequestObjectResult(new { message = ex.Message }); return; }
        temp.GetTempData(c.HttpContext)["error"] = ex.Message;
        // A failing GET must not lead back to itself.
        c.Result = new LocalRedirectResult(HttpMethods.IsGet(c.HttpContext.Request.Method) ? "/Dashboard" : BackUrl(c.HttpContext.Request) ?? "/Dashboard");
    }

    /// <summary>The page of this site the request came from, if any.</summary>
    public static string? BackUrl(HttpRequest r) =>
        Uri.TryCreate(r.Headers.Referer, UriKind.Absolute, out var u) && u.Authority == r.Host.Value && !u.PathAndQuery.StartsWith("//") ? u.PathAndQuery : null;
}
