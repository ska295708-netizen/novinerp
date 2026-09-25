using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.Extensions.Options;
using NovinERP.Contracts;
using NovinERP.Infrastructure.Identity;

namespace NovinERP.Server.Security;

public sealed class PermissionRequirement(string permission) : IAuthorizationRequirement
{
    public string Permission { get; } = permission;
}

/// <summary>هر نام سیاستی که شبیه مجوز باشد (Module.Action) به صورت پویا به سیاست مجوز تبدیل می‌شود.</summary>
public sealed class PermissionPolicyProvider(IOptions<AuthorizationOptions> options) : DefaultAuthorizationPolicyProvider(options)
{
    public override async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        var policy = await base.GetPolicyAsync(policyName);
        if (policy is not null) return policy;
        if (!policyName.Contains('.') && policyName != Permissions.All) return null;
        return new AuthorizationPolicyBuilder().RequireAuthenticatedUser().AddRequirements(new PermissionRequirement(policyName)).Build();
    }
}

public sealed class PermissionHandler(IServiceProvider services) : AuthorizationHandler<PermissionRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        var user = context.User;
        if (user.Identity?.IsAuthenticated != true) return;

        // کلید API: مجوزها مستقیماً در Claim ها
        var direct = user.FindAll(Permissions.ClaimType).Select(c => c.Value).ToList();
        if (direct.Count > 0 && Permissions.Has(direct, requirement.Permission))
        {
            context.Succeed(requirement);
            return;
        }
        if (!Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id)) return;
        using var scope = services.CreateScope();
        var perms = await scope.ServiceProvider.GetRequiredService<PermissionService>().GetPermissionsAsync(id);
        if (Permissions.Has(perms, requirement.Permission)) context.Succeed(requirement);
    }
}

public sealed class ApiKeyAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, ApiKeyService keys)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string Scheme = "ApiKey";
    public const string Header = "X-Api-Key";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(Header, out var raw) || string.IsNullOrWhiteSpace(raw)) return AuthenticateResult.NoResult();
        var key = await keys.ValidateAsync(raw.ToString(), Context.Connection.RemoteIpAddress?.ToString());
        if (key is null) return AuthenticateResult.Fail("کلید API نامعتبر است.");
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, "api:" + key.Name),
            new(ClaimTypes.NameIdentifier, key.Id.ToString()),
            new("api_key", key.Id.ToString())
        };
        claims.AddRange(key.Permissions.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => new Claim(Permissions.ClaimType, p)));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme));
        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme));
    }
}

/// <summary>پس از احراز هویت، مجوزهای کاربر را یک‌بار (async) در UserContext بارگذاری می‌کند.</summary>
public sealed class UserContextMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext http, UserContext context, PermissionService permissions)
    {
        context.IpAddress = http.Connection.RemoteIpAddress?.ToString();
        var user = http.User;
        if (user.Identity?.IsAuthenticated == true)
        {
            var direct = user.FindAll(Permissions.ClaimType).Select(c => c.Value).ToList();
            if (direct.Count > 0) context.Set(user, direct);
            else if (Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
                context.Set(user, await permissions.GetPermissionsAsync(id, http.RequestAborted));
        }
        await next(http);
    }
}

/// <summary>هویت کاربر را برای Circuit بلیزور (اتصال WebSocket) تنظیم می‌کند.</summary>
public sealed class UserCircuitHandler(AuthenticationStateProvider auth, UserContext context, PermissionService permissions) : CircuitHandler
{
    public override async Task OnCircuitOpenedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        await InitializeAsync(auth, context, permissions);
        await base.OnCircuitOpenedAsync(circuit, cancellationToken);
    }

    public static async Task InitializeAsync(AuthenticationStateProvider auth, UserContext context, PermissionService permissions)
    {
        if (context.IsInitialized) return;
        var state = await auth.GetAuthenticationStateAsync();
        var user = state.User;
        if (user.Identity?.IsAuthenticated == true && Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
            context.Set(user, await permissions.GetPermissionsAsync(id));
    }
}
