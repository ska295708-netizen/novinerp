using Microsoft.Extensions.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Maintenance;
using NovinERP.Application.Reports;
using NovinERP.Contracts;
using NovinERP.Infrastructure.Identity;
using NovinERP.Infrastructure.Persistence;

namespace NovinERP.Infrastructure.Jobs;

/// <summary>پایه سرویس‌های دوره‌ای با Scope مستقل و هویت سیستمی.</summary>
public abstract class PeriodicJob(IServiceScopeFactory scopes, ILogger logger) : BackgroundService
{
    protected abstract TimeSpan Interval { get; }
    protected virtual TimeSpan InitialDelay => TimeSpan.FromSeconds(20);
    protected abstract Task RunAsync(IServiceProvider sp, CancellationToken ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(InitialDelay, stoppingToken); } catch (OperationCanceledException) { return; }
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                scope.ServiceProvider.GetRequiredService<UserContext>().SetSystem(GetType().Name);
                await RunAsync(scope.ServiceProvider, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Job {Job} failed", GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}

/// <summary>تولید خودکار دستورات نگهداری پیشگیرانه.</summary>
public sealed class PreventiveMaintenanceJob(IServiceScopeFactory scopes, ILogger<PreventiveMaintenanceJob> logger) : PeriodicJob(scopes, logger)
{
    protected override TimeSpan Interval => TimeSpan.FromMinutes(10);

    protected override async Task RunAsync(IServiceProvider sp, CancellationToken ct)
    {
        var created = await sp.GetRequiredService<MaintenanceService>().GeneratePreventiveOrdersAsync(ct);
        if (created > 0) logger.LogInformation("{Count} preventive maintenance orders created", created);
    }
}

/// <summary>اجرای گزارش‌های زمان‌بندی‌شده و ذخیره/ارسال خودکار.</summary>
public sealed class ScheduledReportJob(IServiceScopeFactory scopes, ILogger<ScheduledReportJob> logger) : PeriodicJob(scopes, logger)
{
    protected override TimeSpan Interval => TimeSpan.FromMinutes(5);

    protected override async Task RunAsync(IServiceProvider sp, CancellationToken ct)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var reports = sp.GetRequiredService<ReportService>();
        var notifier = sp.GetRequiredService<IExternalNotifier>();
        var due = (await db.ScheduledReports.Where(r => r.IsActive).ToListAsync(ct))
            .Where(r => r.LastRunAt is null || r.LastRunAt.Value.AddHours(r.IntervalHours) <= DateTime.UtcNow).ToList();
        foreach (var s in due)
        {
            var from = DateTime.UtcNow.AddDays(-Math.Max(1, s.RangeDays));
            var (content, _, fileName) = await reports.ExportAsync(new ReportRunRequest(s.ReportKey,
                new Dictionary<string, string?> { ["from"] = from.ToString("O"), ["to"] = DateTime.UtcNow.ToString("O") }), s.Format, ct);
            var folder = Path.GetFullPath(string.IsNullOrWhiteSpace(s.OutputFolder) ? "data/reports" : s.OutputFolder);
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, fileName);
            await File.WriteAllBytesAsync(path, content, ct);
            if (!string.IsNullOrWhiteSpace(s.Recipients))
                await notifier.SendAsync(s.Recipients, $"گزارش خودکار: {s.Title ?? s.ReportKey}", $"فایل گزارش تهیه شد: {path}", ct);
            s.LastRunAt = DateTime.UtcNow;
            logger.LogInformation("Scheduled report {Key} written to {Path}", s.ReportKey, path);
        }
        if (due.Count > 0) await db.SaveChangesAsync(ct);
    }
}

public sealed class BackupOptions
{
    public bool Enabled { get; set; } = true;
    public string Folder { get; set; } = "data/backups";
    public int IntervalHours { get; set; } = 24;
    public int KeepLast { get; set; } = 14;
}

/// <summary>پشتیبان‌گیری خودکار پایگاه داده (SQLite: کپی آنلاین، SQL Server: BACKUP DATABASE).</summary>
public sealed class BackupService(AppDbContext db, IOptions<BackupOptions> options, ILogger<BackupService> logger)
{
    public async Task<string> BackupAsync(CancellationToken ct = default)
    {
        var folder = Path.GetFullPath(options.Value.Folder);
        Directory.CreateDirectory(folder);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        string path;
        if (db.Database.IsSqlite())
        {
            path = Path.Combine(folder, $"novinerp-{stamp}.db");
            var source = (SqliteConnection)db.Database.GetDbConnection();
            await source.OpenAsync(ct);
            await using var dest = new SqliteConnection($"Data Source={path}");
            await dest.OpenAsync(ct);
            source.BackupDatabase(dest);
        }
        else if (db.Database.IsSqlServer())
        {
            path = Path.Combine(folder, $"novinerp-{stamp}.bak");
            var dbName = db.Database.GetDbConnection().Database;
            await db.Database.ExecuteSqlRawAsync($"BACKUP DATABASE [{dbName}] TO DISK = N'{path.Replace("'", "''")}' WITH INIT, COMPRESSION", ct);
        }
        else
        {
            throw new BusinessException("برای PostgreSQL از pg_dump یا اسکریپت deploy/backup-postgres.sh استفاده کنید.");
        }
        foreach (var old in Directory.GetFiles(folder, "novinerp-*").OrderByDescending(f => f).Skip(options.Value.KeepLast))
            File.Delete(old);
        logger.LogInformation("Database backup created: {Path}", path);
        return path;
    }
}

public sealed class BackupJob(IServiceScopeFactory scopes, IOptions<BackupOptions> options, ILogger<BackupJob> logger) : PeriodicJob(scopes, logger)
{
    protected override TimeSpan Interval => TimeSpan.FromHours(Math.Max(1, options.Value.IntervalHours));
    protected override TimeSpan InitialDelay => TimeSpan.FromMinutes(5);

    protected override async Task RunAsync(IServiceProvider sp, CancellationToken ct)
    {
        if (!options.Value.Enabled) return;
        await sp.GetRequiredService<BackupService>().BackupAsync(ct);
    }
}

/// <summary>صدور خودکار سند حسابداری تراکنش‌های انبار روزهای گذشته (یک سند خلاصه برای هر روز).</summary>
public sealed class InventoryPostingJob(IServiceScopeFactory scopes, IConfiguration config, ILogger<InventoryPostingJob> logger)
    : PeriodicJob(scopes, logger)
{
    protected override TimeSpan Interval => TimeSpan.FromHours(1);
    protected override TimeSpan InitialDelay => TimeSpan.FromMinutes(2);

    protected override async Task RunAsync(IServiceProvider sp, CancellationToken ct)
    {
        if (!config.GetValue("Finance:AutoPostInventory", true)) return;
        var result = await sp.GetRequiredService<NovinERP.Application.Finance.InventoryPostingService>().PostAsync(null, ct);
        if (result.Vouchers > 0) logger.LogInformation("Inventory posting: {Vouchers} vouchers for {Count} transactions", result.Vouchers, result.Transactions);
    }
}
