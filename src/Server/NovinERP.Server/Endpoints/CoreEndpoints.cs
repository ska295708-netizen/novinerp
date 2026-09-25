using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Common;
using NovinERP.Application.Dashboard;
using NovinERP.Application.Platform;
using NovinERP.Contracts;
using NovinERP.Infrastructure.Identity;
using NovinERP.Infrastructure.Jobs;

namespace NovinERP.Server.Endpoints;

public static class CoreEndpoints
{
    public static RouteGroupBuilder MapAuthEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/auth").WithTags("احراز هویت");

        g.MapPost("/login", async ([FromBody] LoginRequest r, UserManager<AppUser> users, SignInManager<AppUser> signIn, TokenService tokens,
            TwoFactorService twoFactor, HttpContext http) =>
        {
            var user = await users.FindByNameAsync(r.UserName.Trim());
            if (user is null || !user.IsActive) return Results.Unauthorized();
            var check = await signIn.CheckPasswordSignInAsync(user, r.Password, lockoutOnFailure: true);
            if (check.IsLockedOut) return Results.Problem("حساب کاربری به دلیل تلاش‌های ناموفق موقتاً قفل شده است.", statusCode: 423);
            if (!check.Succeeded) return Results.Unauthorized();
            if (await users.GetTwoFactorEnabledAsync(user))
            {
                var twoFactorRequired = new Dictionary<string, object?> { ["requiresTwoFactor"] = true };
                if (string.IsNullOrWhiteSpace(r.TwoFactorCode))
                    return Results.Problem(title: "کد تأیید دومرحله‌ای را وارد کنید.", statusCode: 401, extensions: twoFactorRequired);
                if (!await twoFactor.VerifyLoginCodeAsync(user, r.TwoFactorCode))
                    return await users.IsLockedOutAsync(user)
                        ? Results.Problem("حساب کاربری به دلیل تلاش‌های ناموفق موقتاً قفل شده است.", statusCode: 423)
                        : Results.Problem(title: "کد تأیید دومرحله‌ای نادرست است.", statusCode: 401, extensions: twoFactorRequired);
            }
            return Results.Ok(await tokens.IssueAsync(user, r.DeviceName, http.Connection.RemoteIpAddress?.ToString()));
        }).AllowAnonymous().RequireRateLimiting("login").WithSummary("ورود و دریافت توکن JWT (در صورت فعال بودن، همراه کد دومرحله‌ای)");

        var tf = g.MapGroup("/2fa").RequireAuthorization();
        tf.MapGet("/", async (ClaimsPrincipal p, UserManager<AppUser> users, TwoFactorService s) =>
            await s.StatusAsync(await users.GetUserAsync(p) ?? throw new ForbiddenException()));
        tf.MapPost("/setup", async (ClaimsPrincipal p, UserManager<AppUser> users, TwoFactorService s) =>
            await s.SetupAsync(await users.GetUserAsync(p) ?? throw new ForbiddenException())).WithSummary("کلید و QR برای برنامه احراز هویت");
        tf.MapPost("/enable", async ([FromBody] TwoFactorCodeRequest r, ClaimsPrincipal p, UserManager<AppUser> users, TwoFactorService s) =>
            await s.EnableAsync(await users.GetUserAsync(p) ?? throw new ForbiddenException(), r.Code)).WithSummary("فعال‌سازی و دریافت کدهای بازیابی");
        tf.MapPost("/recovery-codes", async ([FromBody] TwoFactorCodeRequest r, ClaimsPrincipal p, UserManager<AppUser> users, TwoFactorService s) =>
            await s.RegenerateRecoveryCodesAsync(await users.GetUserAsync(p) ?? throw new ForbiddenException(), r.Code));
        tf.MapPost("/disable", async ([FromBody] TwoFactorDisableRequest r, ClaimsPrincipal p, UserManager<AppUser> users, TwoFactorService s) =>
        {
            await s.DisableAsync(await users.GetUserAsync(p) ?? throw new ForbiddenException(), r.Password);
            return OperationResult.Ok("ورود دومرحله‌ای غیرفعال شد.");
        });

        g.MapPost("/refresh", async ([FromBody] RefreshRequest r, TokenService tokens, HttpContext http) =>
            await tokens.RefreshAsync(r.RefreshToken, http.Connection.RemoteIpAddress?.ToString()) is { } res ? Results.Ok(res) : Results.Unauthorized())
            .AllowAnonymous().WithSummary("تمدید توکن");

        g.MapGet("/me", async (ClaimsPrincipal principal, UserManager<AppUser> users, PermissionService perms) =>
        {
            var user = await users.GetUserAsync(principal);
            if (user is null) return Results.Unauthorized();
            return Results.Ok(new UserInfoDto(user.Id, user.UserName!, user.FullName, user.Email, (await users.GetRolesAsync(user)).ToList(),
                await perms.GetPermissionsAsync(user.Id), user.SiteId));
        }).RequireAuthorization();

        g.MapPost("/change-password", async ([FromBody] ChangePasswordRequest r, ClaimsPrincipal principal, UserManager<AppUser> users, TokenService tokens) =>
        {
            var user = await users.GetUserAsync(principal) ?? throw new ForbiddenException();
            var res = await users.ChangePasswordAsync(user, r.CurrentPassword, r.NewPassword);
            if (!res.Succeeded) return Results.Problem(string.Join(" | ", res.Errors.Select(e => e.Description)), statusCode: 400);
            await tokens.RevokeAllAsync(user.Id);
            return Results.Ok(OperationResult.Ok("رمز عبور تغییر کرد."));
        }).RequireAuthorization();

        g.MapPost("/logout", async (ClaimsPrincipal principal, UserManager<AppUser> users, TokenService tokens) =>
        {
            if (await users.GetUserAsync(principal) is { } u) await tokens.RevokeAllAsync(u.Id);
            return Results.Ok();
        }).RequireAuthorization();
        return api;
    }

    public static RouteGroupBuilder MapPlatformEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/dashboard", (DashboardService s, CancellationToken ct) => s.GetAsync(ct))
            .RequireAuthorization(Permissions.Dashboard.View).WithTags("داشبورد").WithSummary("داشبورد کامل کارخانه");

        api.MapGet("/machines/status", (MachineMonitorService s, CancellationToken ct) => s.GetStatusesAsync(null, ct))
            .RequireAuthorization(Permissions.Production.View).WithTags("ماشین‌ها");
        api.MapGet("/machines/{id:guid}/status", async (Guid id, MachineMonitorService s, CancellationToken ct) =>
            (await s.GetStatusesAsync(id, ct)).FirstOrDefault() is { } m ? Results.Ok(m) : Results.NotFound())
            .RequireAuthorization(Permissions.Production.View).WithTags("ماشین‌ها");
        api.MapGet("/machines/{id:guid}/oee", (Guid id, DateTime? from, DateTime? to, Application.Production.OeeService s, CancellationToken ct) =>
            s.CalculateAsync(id, from ?? DateTime.UtcNow.Date, to ?? DateTime.UtcNow, ct))
            .RequireAuthorization(Permissions.Production.View).WithTags("ماشین‌ها");
        api.MapGet("/oee/trend", (Guid? machineId, int? days, Application.Production.OeeService s, CancellationToken ct) => s.DailyTrendAsync(machineId, days ?? 14, ct))
            .RequireAuthorization(Permissions.Production.View).WithTags("ماشین‌ها");

        api.MapGet("/search", (string q, SearchService s, CancellationToken ct) => s.SearchAsync(q, ct)).RequireAuthorization().WithTags("عمومی");

        var n = api.MapGroup("/notifications").WithTags("اعلان‌ها").RequireAuthorization();
        n.MapGet("/", (ClaimsPrincipal p, NotificationService s, CancellationToken ct) =>
            s.GetForUserAsync(Guid.TryParse(p.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null,
                p.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList(), 50, ct));
        n.MapPost("/{id:guid}/read", async (Guid id, NotificationService s, CancellationToken ct) => { await s.MarkReadAsync(id, ct); return Results.Ok(); });

        api.MapGet("/permissions", () => Permissions.GetAll()).RequireAuthorization().WithTags("مدیریت");

        var admin = api.MapGroup("/admin").WithTags("مدیریت");
        admin.MapPost("/users/{id:guid}/reset-2fa", async (Guid id, UserManager<AppUser> users, TwoFactorService s) =>
        {
            var user = await users.FindByIdAsync(id.ToString()) ?? throw new NotFoundException("کاربر", id);
            await s.AdminResetAsync(user);
            return OperationResult.Ok($"ورود دومرحله‌ای «{user.UserName}» بازنشانی شد.");
        }).RequireAuthorization(Permissions.Administration.Users).WithSummary("بازنشانی ورود دومرحله‌ای کاربر (گم شدن گوشی)");
        admin.MapGet("/users", (UserAdminService s, CancellationToken ct) => s.ListUsersAsync(ct)).RequireAuthorization(Permissions.Administration.Users);
        admin.MapPost("/users", ([FromBody] SaveUserRequest r, UserAdminService s, CancellationToken ct) => s.SaveUserAsync(r, ct)).RequireAuthorization(Permissions.Administration.Users);
        admin.MapGet("/roles", (UserAdminService s, CancellationToken ct) => s.ListRolesAsync(ct)).RequireAuthorization(Permissions.Administration.Roles);
        admin.MapPost("/roles", ([FromBody] SaveRoleRequest r, UserAdminService s, CancellationToken ct) => s.SaveRoleAsync(r, ct)).RequireAuthorization(Permissions.Administration.Roles);
        admin.MapDelete("/roles/{id:guid}", async (Guid id, UserAdminService s, CancellationToken ct) => { await s.DeleteRoleAsync(id, ct); return Results.Ok(); })
            .RequireAuthorization(Permissions.Administration.Roles);
        admin.MapPost("/backup", async (BackupService s, CancellationToken ct) => Results.Ok(OperationResult.Ok("پشتیبان تهیه شد: " + Path.GetFileName(await s.BackupAsync(ct)))))
            .RequireAuthorization(Permissions.Administration.Backup);
        var backups = admin.MapGroup("/backups");
        backups.MapGet("/", (BackupService s) => s.List()).RequireAuthorization(Permissions.Administration.Backup).WithSummary("فهرست فایل‌های پشتیبان");
        backups.MapPost("/", async (BackupService s, CancellationToken ct) =>
        {
            var name = Path.GetFileName(await s.BackupAsync(ct));
            return s.List().First(b => b.Name == name);
        }).RequireAuthorization(Permissions.Administration.Backup).WithSummary("تهیه پشتیبان جدید");
        backups.MapGet("/{name}", (string name, BackupService s) =>
            Results.File(s.ResolvePath(name), "application/octet-stream", name, enableRangeProcessing: true))
            .RequireAuthorization(Permissions.Administration.Backup).WithSummary("دانلود فایل پشتیبان");
        backups.MapDelete("/{name}", async (string name, BackupService s, CancellationToken ct) =>
        {
            await s.DeleteAsync(name, ct);
            return OperationResult.Ok("فایل پشتیبان حذف شد.");
        }).RequireAuthorization(Permissions.Administration.Backup);
        backups.MapPost("/upload", async (string fileName, HttpContext http, BackupService s, CancellationToken ct) =>
        {
            if (http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = s.MaxUploadBytes;
            return await s.UploadAsync(http.Request.Body, fileName, ct);
        }).RequireAuthorization(Permissions.Administration.Restore)
            .WithSummary("بارگذاری فایل پشتیبان (بدنه خام درخواست، application/octet-stream) و اعتبارسنجی آن");
        backups.MapPost("/{name}/restore", (string name, [FromBody] RestoreBackupRequest r, BackupService s) =>
            s.RestoreAsync(name, r.Password, CancellationToken.None))
            .RequireAuthorization(Permissions.Administration.Restore)
            .WithSummary("بازیابی کامل پایگاه داده از فایل پشتیبان (پیش از آن پشتیبان ایمنی گرفته می‌شود)");
        admin.MapPost("/api-keys", async ([FromBody] CreateApiKeyRequest r, ApiKeyService s, CancellationToken ct) =>
        {
            var (key, entity) = await s.CreateAsync(r.Name, string.Join(',', r.Permissions), r.ExpiresAt, ct);
            return Results.Ok(new { entity.Id, entity.Name, Key = key, Message = "این کلید فقط یک‌بار نمایش داده می‌شود؛ آن را در جای امن نگهداری کنید." });
        }).RequireAuthorization(Permissions.Integration.Manage);
        return api;
    }
}

public sealed record CreateApiKeyRequest(string Name, IReadOnlyList<string> Permissions, DateTime? ExpiresAt);
