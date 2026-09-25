using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using NovinERP.Application.Abstractions;
using NovinERP.Contracts;
using NovinERP.Domain.Platform;
using NovinERP.Infrastructure.Identity;
using NovinERP.Infrastructure.Persistence;

namespace NovinERP.Infrastructure.Jobs;

public sealed class BackupOptions
{
    public bool Enabled { get; set; } = true;
    public string Folder { get; set; } = "data/backups";
    public int IntervalHours { get; set; } = 24;
    /// <summary>تعداد پشتیبان‌های دوره‌ای/دستی نگهداری‌شده (پشتیبان‌های پیش از بازیابی و بارگذاری‌شده حذف خودکار نمی‌شوند).</summary>
    public int KeepLast { get; set; } = 14;
    /// <summary>
    /// فقط SQL Server: مسیر همین پوشه از دید سرویس SQL Server، وقتی سرور پایگاه داده در ماشین/کانتینر دیگری است
    /// و پوشه به صورت اشتراکی با مسیر متفاوت متصل شده است (مثلاً ‎/var/opt/mssql/backup‎).
    /// </summary>
    public string? ServerFolder { get; set; }
    public int MaxUploadMb { get; set; } = 4096;
    public string PgDumpPath { get; set; } = "pg_dump";
    public string PgRestorePath { get; set; } = "pg_restore";
    public int ToolTimeoutMinutes { get; set; } = 120;
}

/// <summary>
/// پشتیبان‌گیری و بازیابی پایگاه داده از داخل پنل:
/// SQLite با API پشتیبان‌گیری آنلاین، SQL Server با BACKUP/RESTORE DATABASE و PostgreSQL با pg_dump/pg_restore.
/// پیش از هر بازیابی، فایل اعتبارسنجی و یک پشتیبان ایمنی از وضعیت فعلی گرفته می‌شود؛ در صورت شکست، همان پشتیبان برگردانده می‌شود.
/// </summary>
public sealed partial class BackupService(AppDbContext db, IServiceScopeFactory scopes, MaintenanceGate gate, IMemoryCache cache,
    ICurrentUser current, UserManager<AppUser> users, IOptions<BackupOptions> options, ILogger<BackupService> logger)
{
    private enum Provider { Sqlite, SqlServer, PostgreSql }

    [GeneratedRegex(@"^novinerp-(\d{8}-\d{6})(?:-(prerestore|upload))?\.(db|bak|dump)$")]
    private static partial Regex NamePattern();

    private BackupOptions Opt => options.Value;
    public string Folder => Path.GetFullPath(Opt.Folder);

    private Provider Current => db.Database.IsSqlite() ? Provider.Sqlite
        : db.Database.IsSqlServer() ? Provider.SqlServer
        : db.Database.IsNpgsql() ? Provider.PostgreSql
        : throw new BusinessException("پشتیبان‌گیری برای این پایگاه داده پشتیبانی نمی‌شود.");

    /// <summary>پسوند فایل پشتیبان برای پایگاه داده فعلی.</summary>
    public string Extension => Current switch { Provider.Sqlite => ".db", Provider.SqlServer => ".bak", _ => ".dump" };

    public long MaxUploadBytes => Opt.MaxUploadMb * 1024L * 1024L;

    private string LiveConnectionString => db.Database.GetConnectionString() ?? throw new InvalidOperationException("Connection string is not configured.");

    // ------------------------------------------------------------------ فهرست و فایل‌ها
    public IReadOnlyList<BackupFileDto> List()
    {
        if (!Directory.Exists(Folder)) return [];
        return Directory.EnumerateFiles(Folder)
            .Select(f => (Path: f, Match: NamePattern().Match(Path.GetFileName(f))))
            .Where(x => x.Match.Success)
            .Select(x =>
            {
                var info = new FileInfo(x.Path);
                var created = DateTime.SpecifyKind(DateTime.ParseExact(x.Match.Groups[1].Value, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture), DateTimeKind.Utc);
                var kind = x.Match.Groups[2].Success ? x.Match.Groups[2].Value : "backup";
                return new BackupFileDto(info.Name, info.Length, created, kind, KindTitle(kind));
            })
            .OrderByDescending(b => b.CreatedAt).ThenBy(b => b.Name)
            .ToList();
    }

    private static string KindTitle(string kind) => kind switch
    {
        "prerestore" => "ایمنی (پیش از بازیابی)",
        "upload" => "بارگذاری‌شده",
        _ => "دوره‌ای / دستی"
    };

    /// <summary>مسیر کامل فایل پشتیبان با بررسی نام (جلوگیری از دسترسی به فایل‌های دیگر).</summary>
    public string ResolvePath(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !NamePattern().IsMatch(name)) throw new BusinessException("نام فایل پشتیبان معتبر نیست.");
        var path = Path.Combine(Folder, name);
        if (!File.Exists(path)) throw new NotFoundException("فایل پشتیبان", name);
        return path;
    }

    public async Task DeleteAsync(string name, CancellationToken ct = default)
    {
        var path = ResolvePath(name);
        DeleteFile(path);
        await AuditAsync("DeleteBackup", name, null, ct);
        logger.LogInformation("Backup deleted by {User}: {Name}", current.UserName, name);
    }

    private static void DeleteFile(string path)
    {
        File.Delete(path);
        foreach (var extra in new[] { "-wal", "-shm", "-journal" })
            if (File.Exists(path + extra)) File.Delete(path + extra);
    }

    // ------------------------------------------------------------------ تهیه پشتیبان
    public async Task<string> BackupAsync(CancellationToken ct = default)
    {
        var path = await CreateAsync(null, ct);
        Rotate();
        return path;
    }

    private string NewPath(string? tag)
    {
        Directory.CreateDirectory(Folder);
        var stamp = DateTime.UtcNow;
        string path;
        do
        {
            // تقویم میلادی ثابت (فرهنگ جاری برنامه فارسی است)
            path = Path.Combine(Folder, $"novinerp-{stamp.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}{(tag is null ? "" : "-" + tag)}{Extension}");
            stamp = stamp.AddSeconds(1);
        } while (File.Exists(path));
        return path;
    }

    private async Task<string> CreateAsync(string? tag, CancellationToken ct)
    {
        var path = NewPath(tag);
        try
        {
            switch (Current)
            {
                case Provider.Sqlite:
                    await using (var source = new SqliteConnection(LiveConnectionString))
                    await using (var dest = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
                    {
                        await source.OpenAsync(ct);
                        await dest.OpenAsync(ct);
                        source.BackupDatabase(dest);
                        // فایل پشتیبان مستقل (بدون فایل WAL جانبی) تا دانلود و انتقال آن امن باشد
                        await using var cmd = dest.CreateCommand();
                        cmd.CommandText = "PRAGMA journal_mode=DELETE;";
                        await cmd.ExecuteScalarAsync(ct);
                    }
                    break;
                case Provider.SqlServer:
                    await using (var conn = await OpenSqlServerMasterAsync(ct))
                    await using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandTimeout = Opt.ToolTimeoutMinutes * 60;
                        cmd.CommandText = $"BACKUP DATABASE {QuoteSqlServer(SqlServerDatabase)} TO DISK = @path WITH INIT, COPY_ONLY, CHECKSUM";
                        cmd.Parameters.AddWithValue("@path", ServerPath(path));
                        await cmd.ExecuteNonQueryAsync(ct);
                    }
                    break;
                case Provider.PostgreSql:
                    await RunPgToolAsync(Opt.PgDumpPath, ["--format=custom", "--no-owner", "--no-privileges", "--file=" + path], ct);
                    break;
            }
        }
        catch
        {
            if (File.Exists(path)) DeleteFile(path);
            throw;
        }
        logger.LogInformation("Database backup created: {Path}", path);
        return path;
    }

    private void Rotate()
    {
        foreach (var old in List().Where(b => b.Kind == "backup").Skip(Math.Max(1, Opt.KeepLast)))
            DeleteFile(Path.Combine(Folder, old.Name));
    }

    // ------------------------------------------------------------------ بارگذاری
    /// <summary>ذخیره فایل پشتیبان بارگذاری‌شده پس از اعتبارسنجی کامل.</summary>
    public async Task<BackupFileDto> UploadAsync(Stream content, string fileName, CancellationToken ct = default)
    {
        if (!string.Equals(Path.GetExtension(fileName), Extension, StringComparison.OrdinalIgnoreCase))
            throw new BusinessException($"برای پایگاه داده فعلی فقط فایل پشتیبان با پسوند {Extension} قابل بارگذاری است.");
        var path = NewPath("upload");
        var temp = path + ".part";
        try
        {
            await using (var file = File.Create(temp))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await content.ReadAsync(buffer, ct)) > 0)
                {
                    total += read;
                    if (total > MaxUploadBytes) throw new BusinessException($"حجم فایل بیش از حد مجاز ({Opt.MaxUploadMb:#,0} مگابایت) است.");
                    await file.WriteAsync(buffer.AsMemory(0, read), ct);
                }
            }
            File.Move(temp, path);
            await ValidateAsync(path, ct);
            if (Current == Provider.Sqlite) await NormalizeSqliteAsync(path, ct);
        }
        catch
        {
            if (File.Exists(temp)) File.Delete(temp);
            if (File.Exists(path)) DeleteFile(path);
            throw;
        }
        await AuditAsync("UploadBackup", Path.GetFileName(path), new { original = fileName }, ct);
        return List().First(b => b.Name == Path.GetFileName(path));
    }

    // ------------------------------------------------------------------ اعتبارسنجی
    /// <summary>بررسی سالم بودن فایل و تعلق آن به نوین ERP؛ در صورت اشکال BusinessException.</summary>
    public async Task ValidateAsync(string path, CancellationToken ct = default)
    {
        switch (Current)
        {
            case Provider.Sqlite: await ValidateSqliteAsync(path, ct); break;
            case Provider.SqlServer: await ValidateSqlServerAsync(path, ct); break;
            case Provider.PostgreSql: await ValidatePostgresAsync(path, ct); break;
        }
    }

    private async Task ValidateSqliteAsync(string path, CancellationToken ct)
    {
        var header = new byte[16];
        await using (var fs = File.OpenRead(path))
        {
            if (await fs.ReadAtLeastAsync(header, 16, throwOnEndOfStream: false, ct) < 16 || Encoding.ASCII.GetString(header, 0, 15) != "SQLite format 3")
                throw new BusinessException("فایل، پایگاه داده SQLite معتبر نیست.");
        }
        try
        {
            await using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            await conn.OpenAsync(ct);
            if (await ScalarAsync(conn, "PRAGMA quick_check;", ct) is not "ok")
                throw new BusinessException("فایل پشتیبان آسیب دیده است (بررسی سلامت SQLite ناموفق بود).");
            var tables = Convert.ToInt32(await ScalarAsync(conn,
                "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('AspNetUsers','Sites','__EFMigrationsHistory');", ct), CultureInfo.InvariantCulture);
            if (tables < 3) throw new BusinessException("این فایل پشتیبانِ نوین ERP نیست.");
            var applied = new List<string>();
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory;";
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct)) applied.Add(reader.GetString(0));
            }
            EnsureNotNewer(applied);
        }
        catch (SqliteException ex)
        {
            throw new BusinessException("فایل پشتیبان قابل خواندن نیست: " + ex.Message);
        }
    }

    private void EnsureNotNewer(IEnumerable<string> applied)
    {
        var unknown = applied.Except(db.Database.GetMigrations()).ToList();
        if (unknown.Count > 0)
            throw new BusinessException("این پشتیبان مربوط به نسخه جدیدتری از نرم‌افزار است؛ ابتدا نرم‌افزار را به‌روزرسانی کنید. (" + string.Join("، ", unknown) + ")");
    }

    private static async Task<object?> ScalarAsync(SqliteConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return await cmd.ExecuteScalarAsync(ct);
    }

    private static async Task NormalizeSqliteAsync(string path, CancellationToken ct)
    {
        await using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        await conn.OpenAsync(ct);
        await ScalarAsync(conn, "PRAGMA journal_mode=DELETE;", ct);
    }

    private async Task ValidateSqlServerAsync(string path, CancellationToken ct)
    {
        try
        {
            await using var conn = await OpenSqlServerMasterAsync(ct);
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandTimeout = Opt.ToolTimeoutMinutes * 60;
                cmd.CommandText = "RESTORE VERIFYONLY FROM DISK = @path";
                cmd.Parameters.AddWithValue("@path", ServerPath(path));
                await cmd.ExecuteNonQueryAsync(ct);
            }
            var files = await SqlServerBackupFilesAsync(conn, path, ct);
            if (files.Count(f => f.Type == "D") != 1 || files.Count(f => f.Type == "L") != 1)
                throw new BusinessException("ساختار فایل پشتیبان SQL Server پشتیبانی نمی‌شود (انتظار یک فایل داده و یک فایل لاگ).");
        }
        catch (SqlException ex)
        {
            throw new BusinessException("فایل پشتیبان SQL Server معتبر نیست یا سرور به آن دسترسی ندارد: " + ex.Message);
        }
    }

    private async Task ValidatePostgresAsync(string path, CancellationToken ct)
    {
        string list;
        try
        {
            list = await RunPgToolAsync(Opt.PgRestorePath, ["--list", path], ct, connect: false);
        }
        catch (BusinessException ex)
        {
            throw new BusinessException("فایل پشتیبان PostgreSQL معتبر نیست: " + ex.Message);
        }
        if (!list.Contains("TABLE public AspNetUsers", StringComparison.Ordinal) || !list.Contains("TABLE public __EFMigrationsHistory", StringComparison.Ordinal))
            throw new BusinessException("این فایل پشتیبانِ نوین ERP نیست.");
    }

    // ------------------------------------------------------------------ بازیابی
    /// <summary>
    /// بازیابی کامل پایگاه داده از فایل پشتیبان. همه داده‌های فعلی جایگزین می‌شوند؛
    /// پیش از آن یک پشتیبان ایمنی گرفته می‌شود و در صورت خطا، وضعیت قبلی برگردانده می‌شود.
    /// </summary>
    public async Task<RestoreResultDto> RestoreAsync(string name, string password, CancellationToken ct = default)
    {
        if (!current.HasPermission(Permissions.Administration.Restore)) throw new ForbiddenException();
        var user = current.UserId is { } uid ? await users.FindByIdAsync(uid.ToString()) : null;
        if (user is null || !await users.CheckPasswordAsync(user, password ?? ""))
            throw new BusinessException("رمز عبور برای تأیید بازیابی نادرست است.");
        var userName = current.UserName;
        var ip = current.IpAddress;
        var path = ResolvePath(name);
        await ValidateAsync(path, ct);

        logger.LogWarning("Database restore requested by {User} from {Name}", userName, name);
        string safety;
        await using (await gate.EnterAsync("در حال بازیابی پایگاه داده از پشتیبان؛ لطفاً چند لحظه صبر کنید.", TimeSpan.FromSeconds(60), ct))
        {
            // از این نقطه لغو درخواست (بسته شدن مرورگر) نباید بازیابی را نیمه‌کاره بگذارد
            safety = await CreateAsync("prerestore", CancellationToken.None);
            try
            {
                await ReplaceDatabaseAsync(path, CancellationToken.None);
                await AfterReplaceAsync(checkVersion: true);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Restore from {Name} failed; rolling back to {Safety}", name, safety);
                try
                {
                    await ReplaceDatabaseAsync(safety, CancellationToken.None);
                    await AfterReplaceAsync(checkVersion: false);
                }
                catch (Exception rollback)
                {
                    logger.LogCritical(rollback, "Rollback to safety backup {Safety} failed", safety);
                    throw new BusinessException($"بازیابی ناموفق بود و برگرداندن وضعیت قبلی نیز خطا داد. فایل ایمنی «{Path.GetFileName(safety)}» را دستی بازیابی کنید. خطا: {rollback.Message}");
                }
                throw new BusinessException("بازیابی ناموفق بود و پایگاه داده به وضعیت قبل برگردانده شد: " + (ex is BusinessException ? ex.Message : ex.GetBaseException().Message));
            }
            finally
            {
                gate.MarkDataReplaced();
                (cache as MemoryCache)?.Clear();
            }
        }

        await using (var scope = scopes.CreateAsyncScope())
        {
            var fresh = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            fresh.AuditLogs.Add(new AuditLog
            {
                UserName = userName, Action = "Restore", EntityName = "Database", EntityId = name, IpAddress = ip,
                Changes = JsonSerializer.Serialize(new { restored = name, safety = Path.GetFileName(safety) })
            });
            await fresh.SaveChangesAsync(CancellationToken.None);
        }
        logger.LogWarning("Database restored by {User} from {Name} (safety backup {Safety})", userName, name, safety);
        return new RestoreResultDto(name, Path.GetFileName(safety),
            $"پایگاه داده از «{name}» بازیابی شد. نسخه ایمنی وضعیت قبلی: «{Path.GetFileName(safety)}». کاربران بهتر است دوباره وارد شوند.");
    }

    private async Task ReplaceDatabaseAsync(string path, CancellationToken ct)
    {
        switch (Current)
        {
            case Provider.Sqlite:
            {
                SqliteConnection.ClearAllPools();
                await using var source = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
                await using var dest = new SqliteConnection(new SqliteConnectionStringBuilder(LiveConnectionString) { Pooling = false }.ToString());
                await source.OpenAsync(ct);
                await dest.OpenAsync(ct);
                source.BackupDatabase(dest); // جایگزینی اتمیک همه صفحات پایگاه داده
                SqliteConnection.ClearAllPools();
                break;
            }
            case Provider.SqlServer:
                await RestoreSqlServerAsync(path, ct);
                break;
            case Provider.PostgreSql:
                await RestorePostgresAsync(path, ct);
                break;
        }
    }

    /// <summary>ارتقای ساختار (برای پشتیبان نسخه‌های قبلی)، داده‌های پایه لازم و بررسی نسخه.</summary>
    private async Task AfterReplaceAsync(bool checkVersion)
    {
        if (checkVersion)
        {
            await using var scope = scopes.CreateAsyncScope();
            var fresh = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            EnsureNotNewer(await fresh.Database.GetAppliedMigrationsAsync());
        }
        var root = scopes.CreateScope();
        using (root) await root.ServiceProvider.InitializeDatabaseAsync();
    }

    // ------------------------------------------------------------------ SQL Server
    private string SqlServerDatabase => new SqlConnectionStringBuilder(LiveConnectionString).InitialCatalog;

    private static string QuoteSqlServer(string name) => "[" + name.Replace("]", "]]") + "]";

    private string ServerPath(string localPath)
    {
        if (string.IsNullOrWhiteSpace(Opt.ServerFolder)) return localPath;
        var folder = Opt.ServerFolder.TrimEnd('/', '\\');
        return folder + (folder.Contains('\\') ? "\\" : "/") + Path.GetFileName(localPath);
    }

    private async Task<SqlConnection> OpenSqlServerMasterAsync(CancellationToken ct)
    {
        var csb = new SqlConnectionStringBuilder(LiveConnectionString) { InitialCatalog = "master", Pooling = false };
        var conn = new SqlConnection(csb.ConnectionString);
        await conn.OpenAsync(ct);
        return conn;
    }

    private async Task<List<(string Logical, string Type)>> SqlServerBackupFilesAsync(SqlConnection conn, string path, CancellationToken ct)
    {
        var files = new List<(string, string)>();
        await using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = Opt.ToolTimeoutMinutes * 60;
        cmd.CommandText = "RESTORE FILELISTONLY FROM DISK = @path";
        cmd.Parameters.AddWithValue("@path", ServerPath(path));
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            files.Add((reader.GetString(reader.GetOrdinal("LogicalName")), reader.GetString(reader.GetOrdinal("Type"))));
        return files;
    }

    private async Task RestoreSqlServerAsync(string path, CancellationToken ct)
    {
        var dbName = SqlServerDatabase;
        var quoted = QuoteSqlServer(dbName);
        SqlConnection.ClearAllPools();
        await using var conn = await OpenSqlServerMasterAsync(ct);
        var backupFiles = await SqlServerBackupFilesAsync(conn, path, ct);

        // فایل‌های فیزیکی فعلی تا پشتیبانِ سرور دیگر روی همین مسیرها بازیابی شود
        var physical = new Dictionary<string, string>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT type_desc, physical_name FROM sys.master_files WHERE database_id = DB_ID(@db)";
            cmd.Parameters.AddWithValue("@db", dbName);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) physical.TryAdd(reader.GetString(0), reader.GetString(1));
        }

        var sql = new StringBuilder($"RESTORE DATABASE {quoted} FROM DISK = @path WITH REPLACE, CHECKSUM");
        await using var restore = conn.CreateCommand();
        restore.CommandTimeout = Opt.ToolTimeoutMinutes * 60;
        restore.Parameters.AddWithValue("@path", ServerPath(path));
        var i = 0;
        foreach (var (logical, type) in backupFiles)
        {
            if (!physical.TryGetValue(type == "L" ? "LOG" : "ROWS", out var target)) continue;
            sql.Append(CultureInfo.InvariantCulture, $", MOVE @l{i} TO @p{i}");
            restore.Parameters.AddWithValue($"@l{i}", logical);
            restore.Parameters.AddWithValue($"@p{i}", target);
            i++;
        }
        restore.CommandText = sql.ToString();

        await ExecAsync(conn, $"IF DB_ID(@db) IS NOT NULL ALTER DATABASE {quoted} SET SINGLE_USER WITH ROLLBACK IMMEDIATE", dbName, ct);
        try
        {
            await restore.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            await ExecAsync(conn, $"IF DB_ID(@db) IS NOT NULL ALTER DATABASE {quoted} SET MULTI_USER", dbName, CancellationToken.None);
            SqlConnection.ClearAllPools();
        }
    }

    private static async Task ExecAsync(SqlConnection conn, string sql, string dbName, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = 300;
        cmd.Parameters.AddWithValue("@db", dbName);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ------------------------------------------------------------------ PostgreSQL
    private async Task RestorePostgresAsync(string path, CancellationToken ct)
    {
        NpgsqlConnection.ClearAllPools();
        await using (var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(LiveConnectionString) { Pooling = false }.ConnectionString))
        {
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            // قطع اتصال‌های دیگر و خالی کردن کامل طرح تا جداول نسخه‌های جدیدتر هم باقی نمانند
            cmd.CommandText = """
                SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid();
                DROP SCHEMA IF EXISTS public CASCADE;
                CREATE SCHEMA public;
                """;
            cmd.CommandTimeout = 600;
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await RunPgToolAsync(Opt.PgRestorePath, ["--no-owner", "--no-privileges", "--exit-on-error", "--single-transaction", path], ct);
        NpgsqlConnection.ClearAllPools();
    }

    private async Task<string> RunPgToolAsync(string tool, IReadOnlyList<string> args, CancellationToken ct, bool connect = true)
    {
        var psi = new ProcessStartInfo(tool)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (connect)
        {
            var cs = new NpgsqlConnectionStringBuilder(LiveConnectionString);
            psi.ArgumentList.Add("--dbname=" + cs.Database);
            if (!string.IsNullOrEmpty(cs.Host)) psi.Environment["PGHOST"] = cs.Host;
            psi.Environment["PGPORT"] = cs.Port.ToString(CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(cs.Username)) psi.Environment["PGUSER"] = cs.Username;
            if (!string.IsNullOrEmpty(cs.Password)) psi.Environment["PGPASSWORD"] = cs.Password;
            psi.Environment["PGSSLMODE"] = cs.SslMode switch
            {
                SslMode.Disable => "disable", SslMode.Allow => "allow", SslMode.Require => "require",
                SslMode.VerifyCA => "verify-ca", SslMode.VerifyFull => "verify-full", _ => "prefer"
            };
        }

        Process process;
        try
        {
            process = Process.Start(psi) ?? throw new BusinessException($"اجرای {tool} ممکن نشد.");
        }
        catch (Win32Exception)
        {
            throw new BusinessException($"ابزار «{tool}» یافت نشد؛ بسته postgresql-client (هم‌نسخه سرور) را نصب یا مسیر آن را در Backup:PgDumpPath/PgRestorePath تنظیم کنید.");
        }
        using (process)
        {
            var stdout = process.StandardOutput.ReadToEndAsync(ct);
            var stderr = process.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(Opt.ToolTimeoutMinutes));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw new BusinessException($"اجرای {Path.GetFileName(tool)} بیش از زمان مجاز طول کشید.");
            }
            var error = (await stderr).Trim();
            if (process.ExitCode != 0)
                throw new BusinessException($"{Path.GetFileName(tool)} با خطا پایان یافت: {(error.Length > 600 ? error[..600] : error)}");
            return await stdout;
        }
    }

    // ------------------------------------------------------------------ ممیزی
    private async Task AuditAsync(string action, string name, object? details, CancellationToken ct)
    {
        db.AuditLogs.Add(new AuditLog
        {
            UserName = current.UserName, Action = action, EntityName = "Backup", EntityId = name, IpAddress = current.IpAddress,
            Changes = details is null ? null : JsonSerializer.Serialize(details)
        });
        await db.SaveChangesAsync(ct);
    }
}
