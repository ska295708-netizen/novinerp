using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using NovinERP.Infrastructure;
using NovinERP.Infrastructure.Persistence;

namespace NovinERP.Tests;

public class MigrationTests
{
    private static (AppDbContext Db, SqliteConnection Keep) NewSqlite()
    {
        var cs = $"Data Source=file:mig-{Guid.NewGuid():N}?mode=memory&cache=shared";
        var keep = new SqliteConnection(cs);
        keep.Open();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        DependencyInjection.ConfigureProvider(builder, new DatabaseOptions { Provider = "Sqlite", ConnectionString = cs });
        return (new AppDbContext(builder.Options), keep);
    }

    [Fact]
    public void Model_has_no_changes_missing_from_migrations()
    {
        var (db, keep) = NewSqlite();
        using (keep) using (db)
            Assert.False(db.Database.HasPendingModelChanges(), "مدل تغییر کرده است؛ با dotnet ef migrations add مایگریشن جدید بسازید.");
    }

    [Fact]
    public async Task Database_created_by_old_versions_is_baselined_and_upgraded()
    {
        var (db, keep) = NewSqlite();
        await using var _ = db;
        using var __ = keep;
        // نسخه‌های قبلی جداول را با EnsureCreated و بدون تاریخچه مایگریشن می‌ساختند
        var initial = db.Database.GetMigrations().First();
        var migrator = db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync(initial);
        await db.Database.ExecuteSqlRawAsync("DROP TABLE \"__EFMigrationsHistory\"");
        Assert.Empty(await db.Database.GetAppliedMigrationsAsync());

        await DependencyInjection.MigrateAsync(db);

        Assert.Equal(db.Database.GetMigrations(), await db.Database.GetAppliedMigrationsAsync());
        Assert.False(await db.Sites.AnyAsync()); // جداول سالم و قابل استفاده
    }

    [Fact]
    public async Task Empty_database_is_created_from_migrations()
    {
        var (db, keep) = NewSqlite();
        await using var _ = db;
        using var __ = keep;
        await DependencyInjection.MigrateAsync(db);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }
}

/// <summary>آزمون فقط وقتی اجرا می‌شود که متغیر محیطی NOVIN_TEST_POSTGRES تنظیم شده باشد (در CI).</summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NOVIN_TEST_POSTGRES")))
            Skip = "NOVIN_TEST_POSTGRES تنظیم نشده است.";
    }
}

public class PostgresMigrationTests
{
    [PostgresFact]
    public async Task PostgreSql_database_is_created_and_seeded_from_migrations()
    {
        var cs = Environment.GetEnvironmentVariable("NOVIN_TEST_POSTGRES")!;
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        DependencyInjection.ConfigureProvider(builder, new DatabaseOptions { Provider = "PostgreSQL", ConnectionString = cs });
        await using var db = new AppDbContext(builder.Options);
        await db.Database.EnsureDeletedAsync();
        await DependencyInjection.MigrateAsync(db);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.False(await db.Sites.AnyAsync());
    }
}
