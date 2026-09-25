using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using NovinERP.Application.Abstractions;
using NovinERP.Contracts;

namespace NovinERP.Infrastructure.Identity;

/// <summary>
/// نگهدارنده هویت در محدوده (Scope) جاری: درخواست HTTP، Circuit بلیزور یا کار پس‌زمینه.
/// مجوزها یک‌بار به صورت async بارگذاری و نگهداری می‌شوند.
/// </summary>
public sealed class UserContext : ISystemIdentityScope
{
    public ClaimsPrincipal? Principal { get; private set; }
    public IReadOnlyList<string> Permissions { get; private set; } = [];
    public string? IpAddress { get; set; }
    public bool IsSystem { get; private set; }
    public bool IsInitialized { get; private set; }

    public void Set(ClaimsPrincipal principal, IReadOnlyList<string> permissions, string? ip = null)
    {
        Principal = principal;
        Permissions = permissions;
        IpAddress = ip ?? IpAddress;
        IsInitialized = true;
    }

    /// <summary>برای سرویس‌های پس‌زمینه (زمان‌بند، IIoT، ...).</summary>
    public void SetSystem(string name = "system")
    {
        Principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, name)], "system"));
        Permissions = [Contracts.Permissions.All];
        IsSystem = true;
        IsInitialized = true;
    }
}

public sealed class CurrentUser(UserContext context, IHttpContextAccessor http, IServiceProvider services) : ICurrentUser
{
    private ClaimsPrincipal? Principal => context.Principal ?? http.HttpContext?.User;

    public Guid? UserId => Guid.TryParse(Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
    public string UserName => Principal?.Identity?.IsAuthenticated == true ? Principal.Identity.Name ?? "?" : context.IsSystem ? "system" : "anonymous";
    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated == true;
    public Guid? SiteId => Guid.TryParse(Principal?.FindFirstValue("site"), out var s) ? s : null;
    public string? IpAddress => context.IpAddress ?? http.HttpContext?.Connection.RemoteIpAddress?.ToString();

    public bool HasPermission(string permission)
    {
        if (context.IsInitialized) return Permissions.Has(context.Permissions, permission);
        // مسیر پشتیبان: بارگذاری همزمان (فقط اگر میان‌افزار مجوزها را بارگذاری نکرده باشد)
        if (UserId is not { } id) return false;
        var permissions = (PermissionService)services.GetService(typeof(PermissionService))!;
        var perms = permissions.GetPermissionsAsync(id).GetAwaiter().GetResult();
        context.Set(Principal!, perms);
        return Permissions.Has(perms, permission);
    }
}
