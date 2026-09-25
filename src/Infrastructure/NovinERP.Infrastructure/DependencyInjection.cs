using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NovinERP.Application.Abstractions;
using NovinERP.Infrastructure.Export;
using NovinERP.Infrastructure.Identity;
using NovinERP.Infrastructure.Integration;
using NovinERP.Infrastructure.Jobs;
using NovinERP.Infrastructure.Persistence;
using NovinERP.Infrastructure.Seed;
using NovinERP.Infrastructure.Storage;

namespace NovinERP.Infrastructure;

public sealed class DatabaseOptions
{
    /// <summary>Sqlite | SqlServer | PostgreSQL</summary>
    public string Provider { get; set; } = "Sqlite";
    public string ConnectionString { get; set; } = "Data Source=data/novinerp.db";
    public bool AutoCreate { get; set; } = true;
    public bool SeedDemoData { get; set; } = true;
    public string AdminPassword { get; set; } = "Admin@123";
}

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        var dbOptions = config.GetSection("Database").Get<DatabaseOptions>() ?? new DatabaseOptions();
        services.Configure<DatabaseOptions>(config.GetSection("Database"));
        services.Configure<JwtOptions>(config.GetSection("Jwt"));
        services.Configure<StorageOptions>(config.GetSection("Storage"));
        services.Configure<BackupOptions>(config.GetSection("Backup"));
        services.Configure<NotificationChannelsOptions>(config.GetSection("Notifications"));

        if (dbOptions.Provider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase))
        {
            var path = dbOptions.ConnectionString.Split(';').Select(p => p.Split('=', 2)).FirstOrDefault(p => p[0].Trim().Equals("Data Source", StringComparison.OrdinalIgnoreCase))?[1];
            if (path is not null && Path.GetDirectoryName(Path.GetFullPath(path)) is { } dir) Directory.CreateDirectory(dir);
        }

        services.AddDbContext<AppDbContext>(o =>
        {
            switch (dbOptions.Provider.ToLowerInvariant())
            {
                case "sqlserver":
                    o.UseSqlServer(dbOptions.ConnectionString, s => s.EnableRetryOnFailure(5).CommandTimeout(120));
                    break;
                case "postgresql":
                case "postgres":
                    o.UseNpgsql(dbOptions.ConnectionString, s => s.EnableRetryOnFailure(5).CommandTimeout(120));
                    break;
                default:
                    o.UseSqlite(dbOptions.ConnectionString, s => s.CommandTimeout(120));
                    break;
            }
            o.ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning));
        });
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());

        services.AddIdentityCore<AppUser>(o =>
            {
                o.Password.RequiredLength = 6;
                o.Password.RequireNonAlphanumeric = false;
                o.User.RequireUniqueEmail = false;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(10);
            })
            .AddRoles<AppRole>()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddSignInManager()
            .AddClaimsPrincipalFactory<AppClaimsPrincipalFactory>()
            .AddDefaultTokenProviders();

        // کلیدهای رمزنگاری کوکی‌ها و توکن‌ها روی دیسک نگهداری می‌شوند تا پس از راه‌اندازی مجدد نیز معتبر باشند
        services.AddDataProtection().SetApplicationName("NovinERP")
            .PersistKeysToFileSystem(new DirectoryInfo(config["DataProtection:KeysPath"] ?? Path.Combine("data", "keys")));
        services.AddMemoryCache();
        services.AddHttpContextAccessor();
        services.AddScoped<UserContext>();
        services.AddScoped<ISystemIdentityScope>(sp => sp.GetRequiredService<UserContext>());
        services.AddScoped<ICurrentUser, CurrentUser>();
        services.AddScoped<PermissionService>();
        services.AddScoped<TokenService>();
        services.AddScoped<UserAdminService>();
        services.AddScoped<ApiKeyService>();
        services.AddScoped<DataSeeder>();
        services.AddScoped<BackupService>();

        services.AddSingleton<ITabularExporter, TabularExporter>();
        services.AddSingleton<ITabularImporter, TabularImporter>();
        services.AddSingleton<IFileStorage, LocalFileStorage>();
        services.AddSingleton<IExternalNotifier, ExternalNotifier>();

        services.AddSingleton<IntegrationEventQueue>();
        services.TryAddSingleton<IIntegrationEventPublisher, IntegrationEventPublisher>();
        services.AddHttpClient("webhooks", c => c.Timeout = TimeSpan.FromSeconds(15));
        services.AddHttpClient("sms", c => c.Timeout = TimeSpan.FromSeconds(15));
        services.AddHostedService<WebhookDispatcher>();
        services.AddHostedService<PreventiveMaintenanceJob>();
        services.AddHostedService<ScheduledReportJob>();
        services.AddHostedService<BackupJob>();
        return services;
    }

    /// <summary>ایجاد پایگاه داده و داده‌های اولیه در شروع برنامه.</summary>
    public static async Task InitializeDatabaseAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<DatabaseOptions>>().Value;
        sp.GetRequiredService<UserContext>().SetSystem("seeder");
        var db = sp.GetRequiredService<AppDbContext>();
        if (options.AutoCreate) await db.Database.EnsureCreatedAsync(ct);
        if (db.Database.IsSqlite())
        {
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);
            await db.Database.ExecuteSqlRawAsync("PRAGMA synchronous=NORMAL;", ct);
        }
        await sp.GetRequiredService<DataSeeder>().SeedAsync(options.SeedDemoData, options.AdminPassword, ct);
    }
}
