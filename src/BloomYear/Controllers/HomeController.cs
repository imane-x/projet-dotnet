using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BloomYear.Controllers;

[AllowAnonymous]
public class HomeController : Controller
{
    public IActionResult Index() => User.Identity?.IsAuthenticated == true ? RedirectToAction("Index", "Dashboard") : View();
    public IActionResult Privacy() => View();

    [IgnoreAntiforgeryToken, Route("/Home/Error")]
    public IActionResult Error() { Response.StatusCode = 500; return View("Status", 500); }

    [IgnoreAntiforgeryToken, Route("/Home/Status/{code:int}")]
    public IActionResult Status(int code) => View("Status", code);
}
