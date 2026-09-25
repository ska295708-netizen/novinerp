using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NovinERP.Infrastructure.Jobs;
using NovinERP.Infrastructure.Persistence;

namespace NovinERP.Infrastructure.Idempotency;

/// <summary>
/// پاسخ ذخیره‌شده یک درخواست با کلید «Idempotency-Key». اگر کلاینت (مثلاً ترمینال آفلاین) همان درخواست را دوباره بفرستد،
/// همان پاسخ قبلی برگردانده می‌شود و عملیات دوباره اجرا نمی‌شود (جلوگیری از ثبت تکراری تولید یا تراکنش).
/// </summary>
public class IdempotencyRecord
{
    public long Id { get; set; }

    [MaxLength(100)]
    public string Key { get; set; } = string.Empty;

    [MaxLength(256)]
    public string UserName { get; set; } = string.Empty;

    [MaxLength(10)]
    public string Method { get; set; } = string.Empty;

    [MaxLength(500)]
    public string Path { get; set; } = string.Empty;

    /// <summary>۰ یعنی درخواست هنوز در حال پردازش است.</summary>
    public int StatusCode { get; set; }

    [MaxLength(100)]
    public string? ContentType { get; set; }

    public string? ResponseBody { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>حذف رکوردهای قدیمی‌تر از ۷ روز (مهلت ارسال مجدد آفلاین).</summary>
public sealed class IdempotencyCleanupJob(IServiceScopeFactory scopes, ILogger<IdempotencyCleanupJob> logger) : PeriodicJob(scopes, logger)
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(7);
    protected override TimeSpan Interval => TimeSpan.FromHours(6);

    protected override async Task RunAsync(IServiceProvider sp, CancellationToken ct)
    {
        var cutoff = DateTime.UtcNow - Retention;
        await sp.GetRequiredService<AppDbContext>().IdempotencyRecords.Where(r => r.CreatedAt < cutoff).ExecuteDeleteAsync(ct);
    }
}
