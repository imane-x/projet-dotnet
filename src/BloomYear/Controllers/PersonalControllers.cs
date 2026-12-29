using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Models.ViewModels;
using BloomYear.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace BloomYear.Controllers;

public class HabitsController(HabitService habits, CurrentUser user) : BloomController
{
    public async Task<IActionResult> Index(DateOnly? week) => View(await habits.WeekAsync(week ?? user.Today));
    public async Task<IActionResult> Details(int id, DateOnly? month) => await habits.DetailsAsync(id, month) is { } vm ? View(vm) : NotFound();
    [HttpGet] public IActionResult Create() => View("Edit", new HabitForm { StartDate = user.Today });
    [HttpGet] public async Task<IActionResult> Edit(int id) => await habits.FormAsync(id) is { } f ? View(f) : NotFound();
    [HttpPost] public Task<IActionResult> Create(HabitForm f) => SaveAsync(null, f);
    [HttpPost] public Task<IActionResult> Edit(int id, HabitForm f) => SaveAsync(id, f);
    private async Task<IActionResult> SaveAsync(int? id, HabitForm f)
    {
        int? saved = 0;
        if (!await TryAsync(async () => saved = await habits.SaveAsync(id, f))) return View("Edit", f);
        if (saved is null) return NotFound();
        Success(id is null ? "Habit created." : "Habit saved.");
        return RedirectToAction(nameof(Index));
    }
    [HttpPost] public async Task<IActionResult> Toggle(int id, DateOnly date) => await habits.ToggleAsync(id, date) ? Back("/Habits") : NotFound();
    [HttpPost] public async Task<IActionResult> Pause(int id, bool paused) => Done(await habits.SetPausedAsync(id, paused), paused ? "Habit paused. Paused days do not count." : "Habit resumed.", "/Habits");
    [HttpPost]
    public async Task<IActionResult> Delete(int id)
    {
        if (!await habits.DeleteAsync(id)) return NotFound();
        Success("Habit deleted.");
        return RedirectToAction(nameof(Index));
    }
}

public class FinanceController(FinanceService finance, CurrentUser user) : BloomController
{
    public async Task<IActionResult> Index(DateOnly? month) => View(await finance.MonthAsync(month ?? user.Today));

    [HttpGet] public async Task<IActionResult> Income(int? id) => id is null ? View(new IncomeForm { Date = user.Today }) : await finance.IncomeFormAsync(id.Value) is { } f ? View(f) : NotFound();
    [HttpPost]
    public async Task<IActionResult> Income(int? id, IncomeForm f)
    {
        var found = true;
        if (!await TryAsync(async () => found = await finance.SaveIncomeAsync(id, f))) return View(f);
        return found ? Saved("Income saved.", f.Date) : NotFound();
    }
    [HttpGet]
    public async Task<IActionResult> Expense(int? id)
    {
        var f = id is null ? new ExpenseForm { Date = user.Today } : await finance.ExpenseFormAsync(id.Value);
        return f is null ? NotFound() : await ExpenseViewAsync(f);
    }
    [HttpPost]
    public async Task<IActionResult> Expense(int? id, ExpenseForm f)
    {
        var found = true;
        if (!await TryAsync(async () => found = await finance.SaveExpenseAsync(id, f))) return await ExpenseViewAsync(f);
        return found ? Saved("Expense saved.", f.Date) : NotFound();
    }
    private async Task<IActionResult> ExpenseViewAsync(ExpenseForm f) { ViewBag.Categories = await finance.CategoryOptionsAsync(); return View("Expense", f); }
    private RedirectToActionResult Saved(string message, DateOnly date) { Success(message); return RedirectToAction(nameof(Index), new { month = date.MonthStart().ToString("yyyy-MM-dd") }); }

    [HttpPost] public async Task<IActionResult> DeleteIncome(int id) => Done(await finance.DeleteIncomeAsync(id), "Income deleted.", "/Finance");
    [HttpPost] public async Task<IActionResult> DeleteExpense(int id) => Done(await finance.DeleteExpenseAsync(id), "Expense deleted.", "/Finance");
    [HttpPost] public async Task<IActionResult> Category(int? id, string? name) => Done(await finance.SaveCategoryAsync(id, name), "Category saved.", "/Finance");
    [HttpPost] public async Task<IActionResult> DeleteCategory(int id) => Done(await finance.DeleteCategoryAsync(id), "Category deleted.", "/Finance");
    [HttpPost] public async Task<IActionResult> Budget(int id, DateOnly month, decimal? amount) { RequireValid(); return Done(await finance.SetBudgetAsync(id, month, amount), "Budget saved.", "/Finance"); }
    [HttpPost] public async Task<IActionResult> CopyBudgets(DateOnly month) { await finance.CopyBudgetsAsync(month.MonthStart()); Success("Budgets copied from the previous month."); return Back("/Finance"); }
    [HttpPost] public async Task<IActionResult> Savings(int? id, SavingsForm f) { RequireValid(); return Done(await finance.SaveSavingsAsync(id, f), "Savings goal saved.", "/Finance"); }
    [HttpPost]
    public async Task<IActionResult> Contribute(int id, decimal amount, bool withdraw)
    {
        RequireValid();
        return Done(await finance.ContributeAsync(id, withdraw ? -Math.Abs(amount) : Math.Abs(amount)), withdraw ? "Withdrawal recorded." : "Deposit recorded.", "/Finance");
    }
    [HttpPost] public async Task<IActionResult> DeleteSavings(int id) => Done(await finance.DeleteSavingsAsync(id), "Savings goal deleted.", "/Finance");
}

public class ReviewsController(ReviewService reviews, CurrentUser user) : BloomController
{
    public async Task<IActionResult> Index() => View(await reviews.IndexAsync());
    [HttpGet] public async Task<IActionResult> Weekly(DateOnly? week) => View(await reviews.WeeklyAsync(week ?? user.Today));
    [HttpPost] public async Task<IActionResult> Weekly(DateOnly week, [Bind(Prefix = "Form")] WeeklyReviewForm form) { RequireValid(); await reviews.SaveWeeklyAsync(week, form); Success("Weekly review saved."); return RedirectToAction(nameof(Index)); }
    [HttpPost] public async Task<IActionResult> DeleteWeekly(DateOnly week) => Done(await reviews.DeleteWeeklyAsync(week), "Weekly review deleted.", "/Reviews");
    [HttpGet] public async Task<IActionResult> Monthly(DateOnly? month) => View(await reviews.MonthlyAsync(month ?? user.Today));
    [HttpPost] public async Task<IActionResult> Monthly(DateOnly month, [Bind(Prefix = "Form")] MonthlyReviewForm form) { RequireValid(); await reviews.SaveMonthlyAsync(month, form); Success("Monthly review saved."); return RedirectToAction(nameof(Index)); }
    [HttpPost] public async Task<IActionResult> DeleteMonthly(DateOnly month) => Done(await reviews.DeleteMonthlyAsync(month), "Monthly review deleted.", "/Reviews");
}

public class AnalyticsController(AnalyticsService analytics, ReportService reports, CurrentUser user) : BloomController
{
    public async Task<IActionResult> Index(DateOnly? from, DateOnly? to)
    {
        var end = to ?? user.Today;
        var start = from ?? user.Today.MonthStart().AddMonths(-2);
        try { return View(await analytics.RangeAsync(start, end)); }
        catch (RuleException ex) { TempData["error"] = ex.Message; return RedirectToAction(nameof(Index)); }
    }
    public async Task<IActionResult> MonthlyReport(DateOnly? month)
    {
        var m = (month ?? user.Today).MonthStart();
        if (m > user.Today) throw new RuleException("This month has not started yet.");
        return File(await reports.MonthlyAsync(m), "application/pdf", $"BloomYear-{m:yyyy-MM}.pdf");
    }
    public async Task<IActionResult> AnnualReport(int? year)
    {
        var y = year ?? user.Today.Year;
        if (y < 2000 || y > user.Today.Year) throw new RuleException("Choose this year or an earlier one.");
        return File(await reports.AnnualAsync(y), "application/pdf", $"BloomYear-{y}.pdf");
    }
    public async Task<IActionResult> GoalReport() => File(await reports.GoalsAsync(), "application/pdf", $"BloomYear-goals-{user.Today:yyyy-MM-dd}.pdf");
}

public class AssistantController(AssistantService assistant) : BloomController
{
    public async Task<IActionResult> Index() => View(await assistant.ConversationAsync());
    [HttpPost] public async Task<IActionResult> Send(string? text) { await assistant.SendAsync(text); return RedirectToAction(nameof(Index)); }
    [HttpPost]
    public async Task<IActionResult> Accept(int id, [Bind(Prefix = "Proposal")] ProposalForm proposal)
    {
        RequireValid();
        var goal = await assistant.AcceptAsync(id, proposal);
        Success("Plan accepted. The milestones and tasks are in your goal.");
        return RedirectToAction("Details", "Goals", new { id = goal });
    }
    [HttpPost] public async Task<IActionResult> Reject(int id) { await assistant.RejectAsync(id); return RedirectToAction(nameof(Index)); }
    [HttpPost] public async Task<IActionResult> Clear() { await assistant.ClearAsync(); Success("Conversation cleared."); return RedirectToAction(nameof(Index)); }
}

public class NotificationsController(NotificationService notifications) : BloomController
{
    public async Task<IActionResult> Index(bool unread) => View(await notifications.ListAsync(unread));
    public async Task<IActionResult> Count() => Json(new { unread = await notifications.UnreadCountAsync() });
    [HttpPost] public async Task<IActionResult> Open(int id) => await notifications.OpenAsync(id) is { } link ? LocalRedirect(link) : NotFound();
    [HttpPost] public async Task<IActionResult> Read(int id, bool read = true) => await notifications.SetReadAsync(id, read) ? Back("/Notifications") : NotFound();
    [HttpPost] public async Task<IActionResult> ReadAll() { await notifications.MarkAllReadAsync(); Success("All notifications marked as read."); return Back("/Notifications"); }
    [HttpPost] public async Task<IActionResult> Delete(int id) => Done(await notifications.DeleteAsync(id), "Notification deleted.", "/Notifications");
    [HttpPost] public async Task<IActionResult> DeleteRead() { await notifications.DeleteReadAsync(); Success("Read notifications deleted."); return Back("/Notifications"); }
}

public class SettingsController(UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn, NotificationService notifications, AccountDataService data, ILogger<SettingsController> log) : BloomController
{
    private async Task<ApplicationUser> MeAsync() => await users.GetUserAsync(User) ?? throw new InvalidOperationException("The signed-in account no longer exists.");

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var u = await MeAsync();
        return View(new SettingsVm(new() { DisplayName = u.DisplayName, TimeZoneId = u.TimeZoneId, Currency = u.Currency }, await notifications.PreferencesAsync(), u.Email!, u.IsDemo));
    }
    [HttpPost]
    public async Task<IActionResult> Profile([Bind(Prefix = "Profile")] ProfileForm f)
    {
        RequireValid();
        if (!Money.Currencies.Contains(f.Currency)) throw new RuleException("Choose a currency from the list.");
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(f.TimeZoneId, out _)) throw new RuleException("Choose a time zone from the list.");
        var u = await MeAsync();
        (u.DisplayName, u.TimeZoneId, u.Currency) = (f.DisplayName.Trim(), f.TimeZoneId, f.Currency);
        await users.UpdateAsync(u);
        await signIn.RefreshSignInAsync(u); // the name, time zone and currency travel in the cookie
        Success("Profile saved.");
        return RedirectToAction(nameof(Index));
    }
    [HttpPost]
    public async Task<IActionResult> Preferences([Bind(Prefix = "Preferences")] PreferencesForm f) { RequireValid(); await notifications.SavePreferencesAsync(f); Success("Notification preferences saved."); return RedirectToAction(nameof(Index)); }

    [HttpGet] public IActionResult Password() => View(new PasswordForm());
    [HttpPost]
    public async Task<IActionResult> Password(PasswordForm f)
    {
        if (!ModelState.IsValid) return View(f);
        var u = await MeAsync();
        var result = await users.ChangePasswordAsync(u, f.CurrentPassword, f.NewPassword);
        if (!result.Succeeded)
        {
            foreach (var e in result.Errors) ModelState.AddModelError(e.Code == "PasswordMismatch" ? nameof(f.CurrentPassword) : nameof(f.NewPassword), e.Code == "PasswordMismatch" ? "This is not your current password." : e.Description);
            return View(f);
        }
        await signIn.RefreshSignInAsync(u);
        Success("Password changed.");
        return RedirectToAction(nameof(Index));
    }

    [HttpGet] public IActionResult Delete() => View();
    [HttpPost]
    public async Task<IActionResult> Delete(string? password)
    {
        var u = await MeAsync();
        if (!await users.CheckPasswordAsync(u, password ?? "")) { ModelState.AddModelError("password", "This is not your current password."); return View(); }
        await data.DeleteEverythingAsync();
        await signIn.SignOutAsync();
        log.LogInformation("An account was deleted at the request of its owner");
        Success("Your account and all its data were deleted.");
        return RedirectToAction("Login", "Account");
    }
}

/// <summary>Number of unread notifications in the navigation bar.</summary>
public class UnreadViewComponent(NotificationService notifications) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync() => View(await notifications.UnreadCountAsync());
}
