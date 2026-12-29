using System.Net;
using BloomYear.Data;
using BloomYear.Services;
using Microsoft.EntityFrameworkCore;

namespace BloomYear.Infrastructure;

/// <summary>
/// Server-side scheduler. At every interval it generates the due notices of each confirmed account, one scope per account,
/// so that a failure for one account is logged and does not stop the others.
/// </summary>
public class NotificationWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<NotificationWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, config.GetValue("Notifications:IntervalSeconds", 60))));
        do
        {
            try { await RunOnceAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { log.LogError(ex, "Notification run failed; retrying at the next interval"); }
        } while (await WaitAsync(timer, ct));
    }
    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    { try { return await timer.WaitForNextTickAsync(ct); } catch (OperationCanceledException) { return false; } }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        List<string> ids;
        await using (var scope = scopes.CreateAsyncScope())
            ids = await scope.ServiceProvider.GetRequiredService<BloomDbContext>().Users.Where(u => u.EmailConfirmed).Select(u => u.Id).ToListAsync(ct);
        foreach (var id in ids)
            try { await RunForAsync(id, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { log.LogError(ex, "Notices could not be generated for one account"); }
    }

    private async Task RunForAsync(string id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<BloomDbContext>();
        if (await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct) is not { } account) return;
        sp.GetRequiredService<CurrentUser>().Impersonate(account);
        var fresh = await sp.GetRequiredService<NotificationService>().GenerateAsync(ct);
        if (fresh.Count == 0 || !await db.NotificationPreferences.AnyAsync(p => p.EmailEnabled, ct)) return;
        var items = string.Join("", fresh.Select(n => $"<li><strong>{WebUtility.HtmlEncode(n.Title)}</strong><br>{WebUtility.HtmlEncode(n.Message)}</li>"));
        await sp.GetRequiredService<IMailer>().SendAsync(account.Email!, $"BloomYear: {Fmt.Plural(fresh.Count, "new notification")}", $"<ul>{items}</ul>", ct);
    }
}
