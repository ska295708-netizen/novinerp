using System.Text;
using Microsoft.EntityFrameworkCore;
using NovinERP.Infrastructure.Idempotency;
using NovinERP.Infrastructure.Persistence;

namespace NovinERP.Server.Security;

/// <summary>
/// پشتیبانی از هدر استاندارد «Idempotency-Key» برای درخواست‌های تغییر‌دهنده API.
/// کلاینت‌های آفلاین (ترمینال اندروید) هر رویداد را با یک کلید یکتا ارسال می‌کنند؛ اگر پاسخ به دلیل قطع شبکه
/// به کلاینت نرسد و درخواست دوباره ارسال شود، پاسخ ذخیره‌شده برگردانده می‌شود و عملیات تکرار نمی‌شود.
/// </summary>
public sealed class IdempotencyMiddleware(RequestDelegate next)
{
    public const string Header = "Idempotency-Key";
    private const int MaxStoredBody = 256 * 1024;

    public async Task InvokeAsync(HttpContext ctx)
    {
        var method = ctx.Request.Method;
        var mutating = HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method);
        var user = ctx.User.Identity?.IsAuthenticated == true ? ctx.User.Identity.Name : null;
        if (!mutating || user is null || !ctx.Request.Path.StartsWithSegments("/api")
            || !ctx.Request.Headers.TryGetValue(Header, out var values) || string.IsNullOrWhiteSpace(values))
        {
            await next(ctx);
            return;
        }

        var key = values.ToString().Trim();
        if (key.Length > 100)
        {
            await Problem(ctx, 400, "کلید Idempotency-Key حداکثر ۱۰۰ نویسه است.");
            return;
        }

        await using var scope = ctx.RequestServices.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var path = ctx.Request.Path.Value ?? "";

        var existing = await db.IdempotencyRecords.AsNoTracking().FirstOrDefaultAsync(r => r.Key == key && r.UserName == user, ctx.RequestAborted);
        if (existing is not null)
        {
            await ReplayAsync(ctx, existing, method, path);
            return;
        }

        var record = new IdempotencyRecord { Key = key, UserName = user, Method = method, Path = path.Length > 500 ? path[..500] : path };
        db.IdempotencyRecords.Add(record);
        try
        {
            await db.SaveChangesAsync(ctx.RequestAborted);
        }
        catch (DbUpdateException)
        {
            // درخواست تکراری هم‌زمان با همین کلید
            db.ChangeTracker.Clear();
            existing = await db.IdempotencyRecords.AsNoTracking().FirstOrDefaultAsync(r => r.Key == key && r.UserName == user, ctx.RequestAborted);
            if (existing is null) throw;
            await ReplayAsync(ctx, existing, method, path);
            return;
        }

        var original = ctx.Response.Body;
        await using var buffer = new MemoryStream();
        ctx.Response.Body = buffer;
        try
        {
            await next(ctx);
        }
        catch
        {
            ctx.Response.Body = original;
            await ForgetAsync(db, record); // اجازه تلاش مجدد پس از خطای پیش‌بینی‌نشده
            throw;
        }

        ctx.Response.Body = original;
        var contentType = ctx.Response.ContentType;
        var storable = ctx.Response.StatusCode < 500 && buffer.Length <= MaxStoredBody
                       && (contentType is null || contentType.Contains("json") || contentType.StartsWith("text/", StringComparison.Ordinal));
        if (storable)
        {
            record.StatusCode = ctx.Response.StatusCode;
            record.ContentType = contentType;
            record.ResponseBody = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        else
        {
            await ForgetAsync(db, record);
        }
        buffer.Position = 0;
        await buffer.CopyToAsync(original, ctx.RequestAborted);
    }

    private static async Task ForgetAsync(AppDbContext db, IdempotencyRecord record)
    {
        db.IdempotencyRecords.Remove(record);
        await db.SaveChangesAsync(CancellationToken.None);
    }

    private static async Task ReplayAsync(HttpContext ctx, IdempotencyRecord r, string method, string path)
    {
        if (!string.Equals(r.Method, method, StringComparison.OrdinalIgnoreCase) || !string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase))
        {
            await Problem(ctx, 422, "این کلید Idempotency-Key قبلاً برای درخواست دیگری استفاده شده است.");
            return;
        }
        if (r.StatusCode == 0)
        {
            ctx.Response.Headers.RetryAfter = "2";
            await Problem(ctx, 409, "درخواست قبلی با همین کلید هنوز در حال پردازش است.");
            return;
        }
        ctx.Response.StatusCode = r.StatusCode;
        ctx.Response.Headers["Idempotent-Replayed"] = "true";
        if (r.ContentType is not null) ctx.Response.ContentType = r.ContentType;
        if (!string.IsNullOrEmpty(r.ResponseBody)) await ctx.Response.WriteAsync(r.ResponseBody, Encoding.UTF8);
    }

    private static Task Problem(HttpContext ctx, int status, string title)
    {
        ctx.Response.StatusCode = status;
        return Results.Problem(title: title, detail: title, statusCode: status).ExecuteAsync(ctx);
    }
}
