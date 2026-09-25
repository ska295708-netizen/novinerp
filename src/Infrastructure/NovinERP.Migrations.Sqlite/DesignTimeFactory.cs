using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using NovinERP.Infrastructure;
using NovinERP.Infrastructure.Persistence;

namespace NovinERP.Migrations.Sqlite;

/// <summary>سازنده DbContext برای ابزار dotnet-ef (ایجاد مایگریشن بدون اجرای سرور).</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        DependencyInjection.ConfigureProvider(builder, new DatabaseOptions
        {
            Provider = "Sqlite",
            ConnectionString = Environment.GetEnvironmentVariable("NOVIN_DESIGN_CONNECTION") ?? "Data Source=design-time.db"
        });
        return new AppDbContext(builder.Options);
    }
}
