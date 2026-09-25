using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace NovinERP.Infrastructure.Identity;

public class AppUser : IdentityUser<Guid>
{
    public AppUser() => Id = Guid.CreateVersion7();

    [MaxLength(150)]
    public string FullName { get; set; } = string.Empty;

    public Guid? SiteId { get; set; }
    public Guid? EmployeeId { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginAt { get; set; }

    /// <summary>مجوزهای اختصاصی کاربر علاوه بر نقش‌ها (جداشده با کاما).</summary>
    [MaxLength(4000)]
    public string? ExtraPermissions { get; set; }

    [MaxLength(10)]
    public string Theme { get; set; } = "light";
}

public class AppRole : IdentityRole<Guid>
{
    public AppRole() => Id = Guid.CreateVersion7();
    public AppRole(string name) : this() => Name = name;

    [MaxLength(500)]
    public string? Description { get; set; }

    public bool IsSystem { get; set; }
}

public class RefreshToken
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }

    [MaxLength(128)]
    public string TokenHash { get; set; } = string.Empty;

    public DateTime ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? RevokedAt { get; set; }

    [MaxLength(100)]
    public string? Device { get; set; }

    [MaxLength(64)]
    public string? IpAddress { get; set; }
}

/// <summary>افزودن نام کامل و سایت به کوکی ورود.</summary>
public sealed class AppClaimsPrincipalFactory(UserManager<AppUser> users, RoleManager<AppRole> roles, IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<AppUser, AppRole>(users, roles, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(AppUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim("full_name", user.FullName));
        if (user.SiteId.HasValue) identity.AddClaim(new Claim("site", user.SiteId.Value.ToString()));
        return identity;
    }
}
