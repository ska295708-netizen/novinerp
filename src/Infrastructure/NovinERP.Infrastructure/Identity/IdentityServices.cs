using System.Data.Common;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using NovinERP.Application.Abstractions;
using NovinERP.Contracts;
using NovinERP.Domain.Platform;
using NovinERP.Infrastructure.Persistence;

namespace NovinERP.Infrastructure.Identity;

public sealed class JwtOptions
{
    public string Issuer { get; set; } = "NovinERP";
    public string Audience { get; set; } = "NovinERP.Clients";
    /// <summary>کلید امضا؛ در محیط تولید حتماً از متغیر محیطی/Secret استفاده شود (حداقل ۳۲ کاراکتر).</summary>
    public string SigningKey { get; set; } = "CHANGE-ME-novin-erp-development-signing-key-2026!";
    public int AccessTokenMinutes { get; set; } = 60;
    public int RefreshTokenDays { get; set; } = 30;
}

/// <summary>محاسبه و کش مجوزهای مؤثر کاربر (نقش‌ها + مجوزهای اختصاصی).</summary>
public sealed class PermissionService(AppDbContext db, IMemoryCache cache)
{
    public static string CacheKey(Guid userId) => $"perm:{userId}";

    public async Task<IReadOnlyList<string>> GetPermissionsAsync(Guid userId, CancellationToken ct = default)
    {
        if (cache.TryGetValue(CacheKey(userId), out IReadOnlyList<string>? cached) && cached is not null) return cached;
        var roleIds = await db.UserRoles.Where(r => r.UserId == userId).Select(r => r.RoleId).ToListAsync(ct);
        var perms = await db.RoleClaims.Where(c => roleIds.Contains(c.RoleId) && c.ClaimType == Permissions.ClaimType)
            .Select(c => c.ClaimValue!).ToListAsync(ct);
        var extra = await db.Users.Where(u => u.Id == userId).Select(u => u.ExtraPermissions).FirstOrDefaultAsync(ct);
        if (!string.IsNullOrWhiteSpace(extra)) perms.AddRange(extra.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        IReadOnlyList<string> result = perms.Distinct().ToList();
        cache.Set(CacheKey(userId), result, TimeSpan.FromMinutes(5));
        return result;
    }

    public void Invalidate(Guid userId) => cache.Remove(CacheKey(userId));
}

public sealed class TokenService(AppDbContext db, UserManager<AppUser> users, PermissionService permissions, IOptions<JwtOptions> options)
{
    private readonly JwtOptions _opt = options.Value;

    public async Task<LoginResponse> IssueAsync(AppUser user, string? device, string? ip, CancellationToken ct = default)
    {
        var roles = await users.GetRolesAsync(user);
        var perms = await permissions.GetPermissionsAsync(user.Id, ct);
        var expires = DateTime.UtcNow.AddMinutes(_opt.AccessTokenMinutes);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.UserName!),
            new("full_name", user.FullName),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };
        if (user.SiteId.HasValue) claims.Add(new Claim("site", user.SiteId.Value.ToString()));
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_opt.SigningKey));
        var token = new JwtSecurityToken(_opt.Issuer, _opt.Audience, claims, DateTime.UtcNow, expires,
            new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        var access = new JwtSecurityTokenHandler().WriteToken(token);

        var refresh = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.Id, TokenHash = Hash(refresh), ExpiresAt = DateTime.UtcNow.AddDays(_opt.RefreshTokenDays),
            Device = device?.Length > 100 ? device[..100] : device, IpAddress = ip
        });
        user.LastLoginAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        return new LoginResponse(access, expires, refresh,
            new UserInfoDto(user.Id, user.UserName!, user.FullName, user.Email, roles.ToList(), perms, user.SiteId));
    }

    public async Task<LoginResponse?> RefreshAsync(string refreshToken, string? ip, CancellationToken ct = default)
    {
        var hash = Hash(refreshToken);
        var stored = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (stored is null || stored.RevokedAt is not null || stored.ExpiresAt < DateTime.UtcNow) return null;
        var user = await users.FindByIdAsync(stored.UserId.ToString());
        if (user is null || !user.IsActive) return null;
        stored.RevokedAt = DateTime.UtcNow; // چرخش توکن
        return await IssueAsync(user, stored.Device, ip, ct);
    }

    public async Task RevokeAllAsync(Guid userId, CancellationToken ct = default)
    {
        var tokens = await db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAt == null).ToListAsync(ct);
        foreach (var t in tokens) t.RevokedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public TokenValidationParameters ValidationParameters() => new()
    {
        ValidateIssuer = true, ValidIssuer = _opt.Issuer,
        ValidateAudience = true, ValidAudience = _opt.Audience,
        ValidateIssuerSigningKey = true, IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_opt.SigningKey)),
        ValidateLifetime = true, ClockSkew = TimeSpan.FromMinutes(1),
        NameClaimType = ClaimTypes.Name, RoleClaimType = ClaimTypes.Role
    };
}

/// <summary>مدیریت کاربران و نقش‌ها و ماتریس مجوزها.</summary>
public sealed class UserAdminService(AppDbContext db, UserManager<AppUser> users, RoleManager<AppRole> roles, PermissionService permissions, ICurrentUser current)
{
    public async Task<List<UserDto>> ListUsersAsync(CancellationToken ct = default)
    {
        var list = await db.Users.AsNoTracking().OrderBy(u => u.UserName).ToListAsync(ct);
        var userRoles = await (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id select new { ur.UserId, r.Name }).ToListAsync(ct);
        return list.Select(u => new UserDto(u.Id, u.UserName!, u.FullName, u.Email, u.PhoneNumber, u.IsActive,
            userRoles.Where(x => x.UserId == u.Id).Select(x => x.Name!).ToList(), u.LastLoginAt, u.TwoFactorEnabled)).ToList();
    }

    public async Task<OperationResult> SaveUserAsync(SaveUserRequest r, CancellationToken ct = default)
    {
        if (!current.HasPermission(Permissions.Administration.Users)) throw new ForbiddenException();
        AppUser user;
        if (r.Id is { } id)
        {
            user = await users.FindByIdAsync(id.ToString()) ?? throw new NotFoundException("کاربر", id);
            user.UserName = r.UserName;
            user.FullName = r.FullName;
            user.Email = r.Email;
            user.PhoneNumber = r.Phone;
            user.IsActive = r.IsActive;
            Check(await users.UpdateAsync(user));
            if (!string.IsNullOrWhiteSpace(r.Password))
            {
                var token = await users.GeneratePasswordResetTokenAsync(user);
                Check(await users.ResetPasswordAsync(user, token, r.Password));
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(r.Password)) throw new BusinessException("رمز عبور برای کاربر جدید الزامی است.");
            user = new AppUser { UserName = r.UserName, FullName = r.FullName, Email = r.Email, PhoneNumber = r.Phone, IsActive = r.IsActive, EmailConfirmed = true };
            Check(await users.CreateAsync(user, r.Password));
        }
        var currentRoles = await users.GetRolesAsync(user);
        Check(await users.RemoveFromRolesAsync(user, currentRoles.Except(r.Roles)));
        Check(await users.AddToRolesAsync(user, r.Roles.Except(currentRoles)));
        if (!user.IsActive) await users.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue);
        else await users.SetLockoutEndDateAsync(user, null);
        permissions.Invalidate(user.Id);
        db.AuditLogs.Add(new AuditLog { UserName = current.UserName, Action = r.Id is null ? "CreateUser" : "UpdateUser", EntityName = "User", EntityId = user.Id.ToString(),
            Changes = $"{{\"roles\":\"{string.Join(',', r.Roles)}\",\"active\":{r.IsActive.ToString().ToLowerInvariant()}}}" });
        await db.SaveChangesAsync(ct);
        return OperationResult.Ok("کاربر ذخیره شد.", user.Id);
    }

    public async Task<List<RoleDto>> ListRolesAsync(CancellationToken ct = default)
    {
        var list = await db.Roles.AsNoTracking().OrderBy(r => r.Name).ToListAsync(ct);
        var claims = await db.RoleClaims.AsNoTracking().Where(c => c.ClaimType == Permissions.ClaimType).ToListAsync(ct);
        var counts = await db.UserRoles.GroupBy(u => u.RoleId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return list.Select(r => new RoleDto(r.Id, r.Name!, r.Description, claims.Where(c => c.RoleId == r.Id).Select(c => c.ClaimValue!).ToList(), counts.GetValueOrDefault(r.Id))).ToList();
    }

    public async Task<OperationResult> SaveRoleAsync(SaveRoleRequest r, CancellationToken ct = default)
    {
        if (!current.HasPermission(Permissions.Administration.Roles)) throw new ForbiddenException();
        AppRole role;
        if (r.Id is { } id)
        {
            role = await roles.FindByIdAsync(id.ToString()) ?? throw new NotFoundException("نقش", id);
            role.Name = r.Name;
            role.Description = r.Description;
            Check(await roles.UpdateAsync(role));
        }
        else
        {
            role = new AppRole(r.Name) { Description = r.Description };
            Check(await roles.CreateAsync(role));
        }
        var existing = await db.RoleClaims.Where(c => c.RoleId == role.Id && c.ClaimType == Permissions.ClaimType).ToListAsync(ct);
        db.RoleClaims.RemoveRange(existing.Where(c => !r.Permissions.Contains(c.ClaimValue)));
        foreach (var p in r.Permissions.Except(existing.Select(e => e.ClaimValue!)))
            db.RoleClaims.Add(new IdentityRoleClaim<Guid> { RoleId = role.Id, ClaimType = Permissions.ClaimType, ClaimValue = p });
        db.AuditLogs.Add(new AuditLog { UserName = current.UserName, Action = "SaveRole", EntityName = "Role", EntityId = role.Id.ToString(), Changes = $"{{\"permissions\":{r.Permissions.Count}}}" });
        await db.SaveChangesAsync(ct);
        var affected = await db.UserRoles.Where(u => u.RoleId == role.Id).Select(u => u.UserId).ToListAsync(ct);
        foreach (var u in affected) permissions.Invalidate(u);
        return OperationResult.Ok("نقش ذخیره شد.", role.Id);
    }

    public async Task DeleteRoleAsync(Guid id, CancellationToken ct = default)
    {
        if (!current.HasPermission(Permissions.Administration.Roles)) throw new ForbiddenException();
        var role = await roles.FindByIdAsync(id.ToString()) ?? throw new NotFoundException("نقش", id);
        if (role.IsSystem) throw new BusinessException("نقش سیستمی قابل حذف نیست.");
        Check(await roles.DeleteAsync(role));
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded) throw new BusinessException(string.Join(" | ", result.Errors.Select(e => Translate(e))));
    }

    private static string Translate(IdentityError e) => e.Code switch
    {
        "PasswordTooShort" => "رمز عبور کوتاه است.",
        "PasswordRequiresDigit" => "رمز عبور باید شامل عدد باشد.",
        "PasswordRequiresUpper" => "رمز عبور باید شامل حرف بزرگ انگلیسی باشد.",
        "PasswordRequiresLower" => "رمز عبور باید شامل حرف کوچک انگلیسی باشد.",
        "PasswordRequiresNonAlphanumeric" => "رمز عبور باید شامل نماد باشد.",
        "DuplicateUserName" => "نام کاربری تکراری است.",
        "DuplicateRoleName" => "نام نقش تکراری است.",
        "InvalidUserName" => "نام کاربری نامعتبر است (فقط حروف و اعداد انگلیسی).",
        _ => e.Description
    };
}

/// <summary>اعتبارسنجی کلید API سیستم‌های خارجی.</summary>
public sealed class ApiKeyService(AppDbContext db)
{
    public async Task<(string Key, ApiKey Entity)> CreateAsync(string name, string permissions, DateTime? expiresAt, CancellationToken ct = default)
    {
        var raw = "nvk_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        var entity = new ApiKey { Name = name, Prefix = raw[..12], KeyHash = TokenService.Hash(raw), Permissions = permissions, ExpiresAt = expiresAt };
        db.ApiKeys.Add(entity);
        await db.SaveChangesAsync(ct);
        return (raw, entity);
    }

    public async Task<ApiKey?> ValidateAsync(string raw, string? ip, CancellationToken ct = default)
    {
        if (raw.Length < 12) return null;
        var prefix = raw[..12];
        var hash = TokenService.Hash(raw);
        var key = await db.ApiKeys.FirstOrDefaultAsync(k => k.Prefix == prefix && k.KeyHash == hash && k.IsActive, ct);
        if (key is null || key.ExpiresAt < DateTime.UtcNow) return null;
        if (!string.IsNullOrWhiteSpace(key.AllowedIps) && ip is not null &&
            !key.AllowedIps.Split(',', StringSplitOptions.TrimEntries).Contains(ip)) return null;
        if (key.LastUsedAt is null || key.LastUsedAt < DateTime.UtcNow.AddMinutes(-1))
        {
            // به‌روزرسانی مستقیم بدون کنترل هم‌زمانی: درخواست‌های موازی یک گیت‌وی با یک کلید نباید با خطای 409 رد شوند
            var now = DateTime.UtcNow;
            try
            {
                await db.ApiKeys.Where(k => k.Id == key.Id).ExecuteUpdateAsync(u => u.SetProperty(k => k.LastUsedAt, now), ct);
                key.LastUsedAt = now;
            }
            catch (DbException)
            {
                // ثبت زمان آخرین استفاده اطلاعاتی است و نباید احراز هویت را از کار بیندازد
            }
        }
        return key;
    }
}
