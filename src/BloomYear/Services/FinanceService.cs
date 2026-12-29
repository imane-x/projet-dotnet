using BloomYear.Data;
using BloomYear.Infrastructure;
using BloomYear.Models.Entities;
using BloomYear.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace BloomYear.Services;

/// <summary>Remaining budget = sum of the month's budgets minus the spending in the categories that have one.</summary>
public class FinanceService(BloomDbContext db, CurrentUser user)
{
    private static readonly string[] DefaultCategories = ["Housing", "Groceries", "Transport", "Health", "Leisure", "Education", "Other"];

    /// <summary>Called when an account is created.</summary>
    public void AddDefaultCategories() => db.ExpenseCategories.AddRange(DefaultCategories.Select(n => new ExpenseCategory { Name = n }));

    public async Task<FinanceVm> MonthAsync(DateOnly any)
    {
        DateOnly from = any.MonthStart(), to = any.MonthEnd(), trendFrom = from.AddMonths(-5);
        var incomes = await db.Incomes.AsNoTracking().Where(i => i.Date >= trendFrom && i.Date <= to).ToListAsync();
        var expenses = await db.Expenses.AsNoTracking().Include(e => e.ExpenseCategory).Where(e => e.Date >= trendFrom && e.Date <= to).ToListAsync();
        var budgets = await db.Budgets.AsNoTracking().Where(b => b.Year == from.Year && b.Month == from.Month).ToDictionaryAsync(b => b.ExpenseCategoryId, b => b.Amount);
        var inMonth = expenses.Where(e => e.Date >= from).ToList();
        var categories = (await db.ExpenseCategories.AsNoTracking().OrderBy(c => c.Name).ToListAsync())
            .Select(c => new CategoryRow(c.Id, c.Name, inMonth.Where(e => e.ExpenseCategoryId == c.Id).Sum(e => e.Amount), budgets.TryGetValue(c.Id, out var b) ? b : null)).ToList();
        var entries = incomes.Where(i => i.Date >= from).Select(i => new MoneyEntry(true, i.Id, i.Source, null, i.Amount, i.Date, i.Note))
            .Concat(inMonth.Select(e => new MoneyEntry(false, e.Id, e.Label, e.ExpenseCategory.Name, e.Amount, e.Date, e.Note)))
            .OrderByDescending(e => e.Date).ThenByDescending(e => e.Id).ToList();
        var previous = from.AddMonths(-1);
        return new(from, user.Today, user.Currency, incomes.Where(i => i.Date >= from).Sum(i => i.Amount), inMonth.Sum(e => e.Amount),
            budgets.Values.Sum(), categories.Where(c => c.Budget != null).Sum(c => c.Spent), entries, categories, await SavingsAsync(),
            Trend(trendFrom, 6, incomes, expenses), ByCategory("Spending by category", inMonth),
            budgets.Count == 0 && await db.Budgets.AnyAsync(b => b.Year == previous.Year && b.Month == previous.Month));
    }

    private ChartVm Trend(DateOnly from, int months, List<Income> incomes, List<Expense> expenses)
    {
        var list = Enumerable.Range(0, months).Select(i => from.MonthStart().AddMonths(i)).ToList();
        return new("Income and expenses by month", "bar", list.Select(m => m.ToString(months > 12 ? "MMM yy" : "MMM")).ToList(),
            [new("Income", list.Select(m => incomes.Where(i => i.Date.MonthStart() == m).Sum(i => i.Amount)).ToList()),
             new("Expenses", list.Select(m => expenses.Where(e => e.Date.MonthStart() == m).Sum(e => e.Amount)).ToList())], user.Currency);
    }
    private ChartVm ByCategory(string title, List<Expense> expenses)
    {
        var groups = expenses.GroupBy(e => e.ExpenseCategory.Name).Select(g => (g.Key, Sum: g.Sum(e => e.Amount))).OrderByDescending(g => g.Sum).ToList();
        return new(title, "hbar", groups.Select(g => g.Key).ToList(), [new("Spent", groups.Select(g => g.Sum).ToList())], user.Currency, Math.Max(120, 36 * groups.Count + 40));
    }

    public async Task<(decimal Income, decimal Expenses, ChartVm Trend, ChartVm ByCategory)> RangeAsync(DateOnly from, DateOnly to)
    {
        var incomes = await db.Incomes.AsNoTracking().Where(i => i.Date >= from && i.Date <= to).ToListAsync();
        var expenses = await db.Expenses.AsNoTracking().Include(e => e.ExpenseCategory).Where(e => e.Date >= from && e.Date <= to).ToListAsync();
        var months = (to.Year - from.Year) * 12 + to.Month - from.Month + 1;
        return (incomes.Sum(i => i.Amount), expenses.Sum(e => e.Amount), Trend(from, months, incomes, expenses), ByCategory("Spending by category", expenses));
    }

    public async Task<List<SavingsRow>> SavingsAsync()
    {
        var today = user.Today;
        return (await db.SavingsGoals.AsNoTracking().Include(s => s.Contributions).OrderBy(s => s.TargetDate == null).ThenBy(s => s.TargetDate).ToListAsync()).Select(s =>
        {
            var saved = s.Contributions.Sum(c => c.Amount);
            decimal? perMonth = null;
            if (s.TargetDate is { } d && d > today && saved < s.TargetAmount)
                perMonth = Math.Ceiling((s.TargetAmount - saved) / Math.Max(1, (d.Year - today.Year) * 12 + d.Month - today.Month));
            return new SavingsRow(s.Id, s.Name, s.TargetAmount, saved, s.TargetDate, perMonth);
        }).ToList();
    }

    public async Task<IncomeForm?> IncomeFormAsync(int id) => await db.Incomes.AsNoTracking().Where(i => i.Id == id)
        .Select(i => new IncomeForm { Source = i.Source, Amount = i.Amount, Date = i.Date, Note = i.Note }).FirstOrDefaultAsync();
    public async Task<ExpenseForm?> ExpenseFormAsync(int id) => await db.Expenses.AsNoTracking().Where(i => i.Id == id)
        .Select(i => new ExpenseForm { Label = i.Label, ExpenseCategoryId = i.ExpenseCategoryId, Amount = i.Amount, Date = i.Date, Note = i.Note }).FirstOrDefaultAsync();
    public Task<List<Option>> CategoryOptionsAsync() => db.ExpenseCategories.OrderBy(c => c.Name).Select(c => new Option(c.Id, c.Name, null)).ToListAsync();

    public async Task<bool> SaveIncomeAsync(int? id, IncomeForm f)
    {
        var x = id is null ? db.Incomes.Add(new()).Entity : await db.Incomes.FirstOrDefaultAsync(i => i.Id == id);
        if (x is null) return false;
        x.Source = f.Source.Trim(); x.Amount = f.Amount; x.Date = f.Date; x.Note = f.Note?.Trim();
        await db.SaveChangesAsync();
        return true;
    }
    public async Task<bool> SaveExpenseAsync(int? id, ExpenseForm f)
    {
        if (!await db.ExpenseCategories.AnyAsync(c => c.Id == f.ExpenseCategoryId)) throw new RuleException("Choose one of your categories.", nameof(f.ExpenseCategoryId));
        var x = id is null ? db.Expenses.Add(new()).Entity : await db.Expenses.FirstOrDefaultAsync(i => i.Id == id);
        if (x is null) return false;
        x.Label = f.Label.Trim(); x.ExpenseCategoryId = f.ExpenseCategoryId; x.Amount = f.Amount; x.Date = f.Date; x.Note = f.Note?.Trim();
        await db.SaveChangesAsync();
        return true;
    }

    /// <summary>Deletes one record by key; false when it does not exist for this user.</summary>
    private async Task<bool> DeleteAsync<T>(int id) where T : OwnedEntity
    {
        var x = await db.Set<T>().FirstOrDefaultAsync(e => e.Id == id);
        if (x is null) return false;
        db.Remove(x);
        await db.SaveChangesAsync();
        return true;
    }
    public Task<bool> DeleteIncomeAsync(int id) => DeleteAsync<Income>(id);
    public Task<bool> DeleteExpenseAsync(int id) => DeleteAsync<Expense>(id);
    public Task<bool> DeleteSavingsAsync(int id) => DeleteAsync<SavingsGoal>(id);

    public async Task<bool> SaveCategoryAsync(int? id, string? name)
    {
        name = name?.Trim() ?? "";
        if (name.Length is < 2 or > 60) throw new RuleException("Give the category a name of 2 to 60 characters.");
        if (await db.ExpenseCategories.AnyAsync(c => c.Name == name && c.Id != id)) throw new RuleException($"You already have a category called \"{name}\".");
        var x = id is null ? db.ExpenseCategories.Add(new()).Entity : await db.ExpenseCategories.FirstOrDefaultAsync(c => c.Id == id);
        if (x is null) return false;
        x.Name = name;
        await db.SaveChangesAsync();
        return true;
    }
    public async Task<bool> DeleteCategoryAsync(int id)
    {
        var n = await db.Expenses.CountAsync(e => e.ExpenseCategoryId == id);
        if (n > 0) throw new RuleException($"This category still has {Fmt.Plural(n, "expense")}. Move them to another category first.");
        return await DeleteAsync<ExpenseCategory>(id);
    }

    /// <summary>Sets, changes or (with zero or nothing) removes the budget of a category for a month.</summary>
    public async Task<bool> SetBudgetAsync(int categoryId, DateOnly month, decimal? amount)
    {
        if (amount is < 0 or > 999999999) throw new RuleException("Enter a budget of zero or more.");
        if (!await db.ExpenseCategories.AnyAsync(c => c.Id == categoryId)) return false;
        var b = await db.Budgets.FirstOrDefaultAsync(b => b.ExpenseCategoryId == categoryId && b.Year == month.Year && b.Month == month.Month);
        if (amount is null or 0) { if (b != null) db.Budgets.Remove(b); }
        else if (b is null) db.Budgets.Add(new() { ExpenseCategoryId = categoryId, Year = month.Year, Month = month.Month, Amount = amount.Value });
        else b.Amount = amount.Value;
        await db.SaveChangesAsync();
        return true;
    }
    public async Task CopyBudgetsAsync(DateOnly month)
    {
        var p = month.AddMonths(-1);
        if (await db.Budgets.AnyAsync(b => b.Year == month.Year && b.Month == month.Month)) throw new RuleException("This month already has budgets.");
        foreach (var b in await db.Budgets.AsNoTracking().Where(b => b.Year == p.Year && b.Month == p.Month).ToListAsync())
            db.Budgets.Add(new() { ExpenseCategoryId = b.ExpenseCategoryId, Year = month.Year, Month = month.Month, Amount = b.Amount });
        await db.SaveChangesAsync();
    }

    public async Task<bool> SaveSavingsAsync(int? id, SavingsForm f)
    {
        var x = id is null ? db.SavingsGoals.Add(new()).Entity : await db.SavingsGoals.FirstOrDefaultAsync(c => c.Id == id);
        if (x is null) return false;
        x.Name = f.Name.Trim(); x.TargetAmount = f.TargetAmount; x.TargetDate = f.TargetDate;
        await db.SaveChangesAsync();
        return true;
    }
    public async Task<bool> ContributeAsync(int id, decimal amount)
    {
        var s = await db.SavingsGoals.Include(s => s.Contributions).FirstOrDefaultAsync(s => s.Id == id);
        if (s is null) return false;
        if (amount == 0 || Math.Abs(amount) > 999999999) throw new RuleException("Enter an amount other than zero.");
        if (s.Contributions.Sum(c => c.Amount) + amount < 0) throw new RuleException("You cannot take out more than you have saved.");
        s.Contributions.Add(new() { Amount = amount, Date = user.Today });
        await db.SaveChangesAsync();
        return true;
    }
}
