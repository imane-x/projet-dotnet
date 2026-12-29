using System.Security.Claims;
using BloomYear.Models.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace BloomYear.Infrastructure;

/// <summary>
/// The account the current scope works for. In a request it comes from the signed-in principal and
/// never from request data; background jobs call <see cref="Impersonate"/> in their own scope.
/// </summary>
public class CurrentUser(IHttpContextAccessor http, TimeProvider time)
{
    public const string TimeZoneClaim = "bloom:tz", CurrencyClaim = "bloom:cur", NameClaim = "bloom:name", DemoClaim = "bloom:demo";
    private ApplicationUser? _user;
    private ClaimsPrincipal? P => http.HttpContext?.User;

    public string? UserId => _user?.Id ?? P?.FindFirstValue(ClaimTypes.NameIdentifier);
    public string RequiredId => UserId ?? throw new InvalidOperationException("No signed-in user in this scope.");
    public string DisplayName => _user?.DisplayName ?? P?.FindFirstValue(NameClaim) ?? "";
    public string Currency => _user?.Currency ?? P?.FindFirstValue(CurrencyClaim) ?? "EUR";
    public bool IsDemo => _user?.IsDemo ?? P?.HasClaim(DemoClaim, "1") ?? false;
    public DateTime UtcNow => time.GetUtcNow().UtcDateTime;
    /// <summary>The user's wall-clock time.</summary>
    public DateTime Now => TimeZoneInfo.ConvertTimeFromUtc(UtcNow, Zone);
    public DateOnly Today => DateOnly.FromDateTime(Now);
    private TimeZoneInfo Zone =>
        TimeZoneInfo.TryFindSystemTimeZoneById(_user?.TimeZoneId ?? P?.FindFirstValue(TimeZoneClaim) ?? "UTC", out var z) ? z : TimeZoneInfo.Utc;
    public DateTime ToLocal(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);

    public void Impersonate(ApplicationUser user) => _user = user;
}

public class BloomClaimsFactory(UserManager<ApplicationUser> users, IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<ApplicationUser>(users, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(ApplicationUser user)
    {
        var id = await base.GenerateClaimsAsync(user);
        id.AddClaim(new(CurrentUser.NameClaim, user.DisplayName));
        id.AddClaim(new(CurrentUser.TimeZoneClaim, user.TimeZoneId));
        id.AddClaim(new(CurrentUser.CurrencyClaim, user.Currency));
        if (user.IsDemo) id.AddClaim(new(CurrentUser.DemoClaim, "1"));
        return id;
    }
}
