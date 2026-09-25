using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NovinERP.Application;
using NovinERP.Application.Abstractions;
using NovinERP.Contracts;
using NovinERP.Domain.Platform;
using NovinERP.Infrastructure;
using NovinERP.Infrastructure.Identity;
using NovinERP.Infrastructure.Jobs;
using NovinERP.Infrastructure.Persistence;

namespace NovinERP.Tests;

/// <summary>میزبان مستقل برای آزمون پشتیبان‌گیری/بازیابی روی یک پایگاه داده جدا.</summary>
public sealed class BackupHost : IAsyncDisposable
{
    public const string Password = "Restore@123";
    public string Folder { get; }
    public ServiceProvider Services { get; }

    public BackupHost(string provider, string connectionString, string folder, string? serverFolder = null)
    {
        Folder = folder;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:Provider"] = provider,
            ["Database:ConnectionString"] = connectionString,
            ["Database:SeedDemoData"] = "false",
            ["Database:AdminPassword"] = Password,
            ["Backup:Folder"] = folder,
            ["Backup:KeepLast"] = "2",
            ["Backup:ServerFolder"] = serverFolder,
            ["Jwt:SigningKey"] = "test-signing-key-test-signing-key-123456"
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddSingleton<IConfiguration>(config);
        services.AddApplication();
        services.AddInfrastructure(config);
        services.AddSingleton<ILiveNotifier, NullLiveNotifier>();
        services.AddSingleton<IDeviceGateway, FakeGateway>();
        Services = services.BuildServiceProvider();
    }

    public Task InitializeAsync() => Services.InitializeDatabaseAsync();

    /// <summary>دامنه‌ای با هویت کاربر admin (برای بررسی رمز عبور هنگام بازیابی).</summary>
    public async Task<AsyncServiceScope> AdminScopeAsync(params string[] permissions)
    {
        var scope = Services.CreateAsyncScope();
        var admin = await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().FindByNameAsync("admin");
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "admin"), new Claim(ClaimTypes.NameIdentifier, admin!.Id.ToString())], "test"));
        scope.ServiceProvider.GetRequiredService<UserContext>().Set(principal, permissions.Length == 0 ? [Permissions.All] : permissions);
        return scope;
    }

    public async Task SetMarkerAsync(string value)
    {
        await using var scope = Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<UserContext>().SetSystem("test");
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var s = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == "Test.Marker");
        if (s is null) db.AppSettings.Add(new AppSetting { Key = "Test.Marker", Group = "Test", Value = value });
        else s.Value = value;
        await db.SaveChangesAsync();
    }

    public async Task<string?> MarkerAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.AppSettings.Where(x => x.Key == "Test.Marker").Select(x => x.Value).FirstOrDefaultAsync();
    }

    public ValueTask DisposeAsync()
    {
        Services.Dispose();
        SqliteConnection.ClearAllPools();
        return ValueTask.CompletedTask;
    }

    /// <summary>سناریوی کامل: پشتیبان، تغییر داده، بازیابی و بررسی بازگشت داده، نسخه ایمنی و ممیزی.</summary>
    public async Task RoundTripAsync()
    {
        await SetMarkerAsync("before");
        string backup;
        await using (var s = await AdminScopeAsync())
            backup = Path.GetFileName(await s.ServiceProvider.GetRequiredService<BackupService>().BackupAsync());
        await SetMarkerAsync("after");

        RestoreResultDto result;
        await using (var s = await AdminScopeAsync())
            result = await s.ServiceProvider.GetRequiredService<BackupService>().RestoreAsync(backup, Password);

        Assert.Equal("before", await MarkerAsync());
        Assert.Equal(backup, result.Restored);
        await using (var s = await AdminScopeAsync())
        {
            var list = s.ServiceProvider.GetRequiredService<BackupService>().List();
            Assert.Contains(list, b => b.Name == result.SafetyBackup && b.Kind == "prerestore");
            var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == "Restore" && a.EntityId == backup && a.UserName == "admin"));
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }

        // بازگشت به وضعیت پیش از بازیابی با نسخه ایمنی
        await using (var s = await AdminScopeAsync())
            await s.ServiceProvider.GetRequiredService<BackupService>().RestoreAsync(result.SafetyBackup, Password);
        Assert.Equal("after", await MarkerAsync());
        Assert.False(Services.GetRequiredService<MaintenanceGate>().IsActive);
    }
}

public class SqliteBackupTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "novin-backup-" + Guid.NewGuid().ToString("N"));
    private BackupHost _host = default!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _host = new BackupHost("Sqlite", $"Data Source={Path.Combine(_dir, "live.db")}", Path.Combine(_dir, "backups"));
        await _host.InitializeAsync();
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
        try { Directory.Delete(_dir, true); } catch (IOException) { /* ignore */ }
    }

    [Fact]
    public Task Restore_replaces_data_and_keeps_a_safety_copy() => _host.RoundTripAsync();

    [Fact]
    public async Task Backup_of_an_older_version_is_upgraded_after_restore()
    {
        // پایگاه داده‌ای که فقط تا نخستین مهاجرت ساخته شده (نسخه قدیمی نرم‌افزار)
        var name = "novinerp-20200101-000000-upload.db";
        var path = Path.Combine(_host.Folder, name);
        Directory.CreateDirectory(_host.Folder);
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        NovinERP.Infrastructure.DependencyInjection.ConfigureProvider(builder, new DatabaseOptions { Provider = "Sqlite", ConnectionString = $"Data Source={path};Pooling=false" });
        await using (var old = new AppDbContext(builder.Options))
        {
            var first = old.Database.GetMigrations().First();
            await old.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync(first);
        }

        await using (var s = await _host.AdminScopeAsync())
            await s.ServiceProvider.GetRequiredService<BackupService>().RestoreAsync(name, BackupHost.Password);

        await using var check = _host.Services.CreateAsyncScope();
        var db = check.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.True(await db.Users.AnyAsync(u => u.UserName == "admin"));
        Assert.True(await db.Accounts.AnyAsync()); // کدینگ حساب‌ها (مهاجرت جدیدتر) ساخته شد
        Assert.Null(await _host.MarkerAsync());
    }

    [Fact]
    public async Task Restarting_without_demo_data_does_not_seed_twice()
    {
        await _host.InitializeAsync(); // راه‌اندازی دوم برنامه روی همان پایگاه داده
        await using var s = _host.Services.CreateAsyncScope();
        var db = s.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await db.AppSettings.CountAsync(x => x.Key == "Company.Name"));
    }

    [Fact]
    public async Task Restore_requires_password_and_permission()
    {
        await using var s = await _host.AdminScopeAsync();
        var svc = s.ServiceProvider.GetRequiredService<BackupService>();
        var name = Path.GetFileName(await svc.BackupAsync());
        await Assert.ThrowsAsync<BusinessException>(() => svc.RestoreAsync(name, "wrong"));

        await using var limited = await _host.AdminScopeAsync(Permissions.Administration.Backup);
        await Assert.ThrowsAsync<ForbiddenException>(() => limited.ServiceProvider.GetRequiredService<BackupService>().RestoreAsync(name, BackupHost.Password));
    }

    [Theory]
    [InlineData("../live.db")]
    [InlineData("novinerp-20250101-000000.db/../../live.db")]
    [InlineData("other.db")]
    public async Task Only_backup_file_names_are_accepted(string name)
    {
        await using var s = await _host.AdminScopeAsync();
        Assert.Throws<BusinessException>(() => s.ServiceProvider.GetRequiredService<BackupService>().ResolvePath(name));
    }

    [Fact]
    public async Task Upload_validates_the_file()
    {
        await using var s = await _host.AdminScopeAsync();
        var svc = s.ServiceProvider.GetRequiredService<BackupService>();

        await Assert.ThrowsAsync<BusinessException>(() => svc.UploadAsync(new MemoryStream("not a database"u8.ToArray()), "x.db"));
        await Assert.ThrowsAsync<BusinessException>(() => svc.UploadAsync(new MemoryStream([1, 2, 3]), "x.bak"));

        // پایگاه داده SQLite سالم ولی متعلق به برنامه دیگر
        var foreign = Path.Combine(_dir, "foreign.db");
        await using (var c = new SqliteConnection($"Data Source={foreign};Pooling=false"))
        {
            await c.OpenAsync();
            await using var cmd = c.CreateCommand();
            cmd.CommandText = "CREATE TABLE t(x);";
            await cmd.ExecuteNonQueryAsync();
        }
        await using (var fs = File.OpenRead(foreign))
            await Assert.ThrowsAsync<BusinessException>(() => svc.UploadAsync(fs, "foreign.db"));

        // پشتیبان نسخه جدیدتر نرم‌افزار
        var newer = await svc.BackupAsync();
        await using (var c = new SqliteConnection($"Data Source={newer};Pooling=false"))
        {
            await c.OpenAsync();
            await using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ('29990101000000_Future', '99');";
            await cmd.ExecuteNonQueryAsync();
        }
        await using (var fs = File.OpenRead(newer))
        {
            var ex = await Assert.ThrowsAsync<BusinessException>(() => svc.UploadAsync(fs, "newer.db"));
            Assert.Contains("جدیدتر", ex.Message);
        }

        // فایل سالم
        var good = await svc.BackupAsync();
        await using (var fs = File.OpenRead(good))
        {
            var saved = await svc.UploadAsync(fs, "novin-backup.db");
            Assert.Equal("upload", saved.Kind);
            Assert.True(File.Exists(svc.ResolvePath(saved.Name)));
        }
        Assert.DoesNotContain(Directory.GetFiles(_host.Folder), f => f.EndsWith(".part", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Rotation_keeps_only_the_latest_regular_backups()
    {
        await using var s = await _host.AdminScopeAsync();
        var svc = s.ServiceProvider.GetRequiredService<BackupService>();
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            // فرهنگ برنامه فارسی با تقویم هجری شمسی است؛ نام فایل‌ها باید میلادی بماند
            var fa = new System.Globalization.CultureInfo("fa-IR");
            fa.DateTimeFormat.Calendar = new System.Globalization.PersianCalendar();
            System.Globalization.CultureInfo.CurrentCulture = fa;
            for (var i = 0; i < 4; i++) await svc.BackupAsync();
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
        var list = svc.List();
        Assert.Equal(2, list.Count(b => b.Kind == "backup")); // Backup:KeepLast = 2
        Assert.All(list, b => Assert.True(Math.Abs((b.CreatedAt - DateTime.UtcNow).TotalMinutes) < 5, b.Name));
    }
}

public class MaintenanceGateTests
{
    [Fact]
    public async Task Entering_maintenance_waits_for_running_work_and_blocks_new_work()
    {
        var gate = new MaintenanceGate();
        var lease = gate.TryBeginWork();
        Assert.NotNull(lease);

        var enter = gate.EnterAsync("test", TimeSpan.FromSeconds(10));
        await Task.Delay(100);
        Assert.False(enter.IsCompleted);
        Assert.True(gate.IsActive);
        Assert.Null(gate.TryBeginWork());
        var waiting = gate.BeginWorkAsync();
        await Task.Delay(50);
        Assert.False(waiting.IsCompleted);

        lease!.Dispose();
        var scope = await enter;
        await Assert.ThrowsAsync<BusinessException>(() => gate.EnterAsync("again", TimeSpan.FromSeconds(1)));
        gate.MarkDataReplaced();
        await scope.DisposeAsync();

        (await waiting.WaitAsync(TimeSpan.FromSeconds(5))).Dispose();
        Assert.False(gate.IsActive);
        Assert.Equal(1, gate.Generation);
        using var after = gate.TryBeginWork();
        Assert.NotNull(after);
    }

    [Fact]
    public async Task Maintenance_is_abandoned_when_work_does_not_finish_in_time()
    {
        var gate = new MaintenanceGate();
        using var stuck = gate.TryBeginWork();
        await Assert.ThrowsAsync<BusinessException>(() => gate.EnterAsync("test", TimeSpan.FromMilliseconds(100)));
        Assert.False(gate.IsActive);
        using var next = gate.TryBeginWork();
        Assert.NotNull(next);
    }
}

public class PostgresBackupTests
{
    [PostgresFact]
    public async Task PostgreSql_backup_and_restore_round_trip()
    {
        var cs = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("NOVIN_TEST_POSTGRES")!);
        cs.Database += "_restore";
        var dir = Path.Combine(Path.GetTempPath(), "novin-pgbackup-" + Guid.NewGuid().ToString("N"));
        await using (var host = new BackupHost("PostgreSQL", cs.ConnectionString, dir))
        {
            await using (var s = host.Services.CreateAsyncScope())
                await s.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureDeletedAsync();
            await host.InitializeAsync();
            await host.RoundTripAsync();
        }
        Directory.Delete(dir, true);
    }
}

/// <summary>نیازمند NOVIN_TEST_SQLSERVER و پوشه‌ای مشترک بین آزمون و سرویس SQL Server (NOVIN_TEST_SQLSERVER_FOLDER و در صورت تفاوت مسیر، NOVIN_TEST_SQLSERVER_SERVER_FOLDER).</summary>
public sealed class SqlServerFactAttribute : FactAttribute
{
    public SqlServerFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NOVIN_TEST_SQLSERVER"))
            || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NOVIN_TEST_SQLSERVER_FOLDER")))
            Skip = "NOVIN_TEST_SQLSERVER / NOVIN_TEST_SQLSERVER_FOLDER تنظیم نشده است.";
    }
}

public class SqlServerBackupTests
{
    [SqlServerFact]
    public async Task SqlServer_backup_and_restore_round_trip()
    {
        var folder = Path.Combine(Environment.GetEnvironmentVariable("NOVIN_TEST_SQLSERVER_FOLDER")!, Guid.NewGuid().ToString("N"));
        var serverRoot = Environment.GetEnvironmentVariable("NOVIN_TEST_SQLSERVER_SERVER_FOLDER");
        var serverFolder = string.IsNullOrWhiteSpace(serverRoot) ? null : serverRoot.TrimEnd('/') + "/" + Path.GetFileName(folder);
        Directory.CreateDirectory(folder);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, (UnixFileMode)0b111_111_111); // نوشتن توسط سرویس SQL Server
        await using (var host = new BackupHost("SqlServer", Environment.GetEnvironmentVariable("NOVIN_TEST_SQLSERVER")!, folder, serverFolder))
        {
            await using (var s = host.Services.CreateAsyncScope())
                await s.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureDeletedAsync();
            await host.InitializeAsync();
            await host.RoundTripAsync();
        }
    }
}
