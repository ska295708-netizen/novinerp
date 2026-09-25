using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using NovinERP.Infrastructure;
using NovinERP.Infrastructure.Persistence;

namespace NovinERP.Migrations.PostgreSql;

/// <summary>سازنده DbContext برای ابزار dotnet-ef (ایجاد مایگریشن بدون اجرای سرور).</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        DependencyInjection.ConfigureProvider(builder, new DatabaseOptions
        {
            Provider = "PostgreSQL",
            ConnectionString = Environment.GetEnvironmentVariable("NOVIN_DESIGN_CONNECTION") ?? "Host=localhost;Database=novinerp;Username=postgres;Password=postgres"
        });
        return new AppDbContext(builder.Options);
    }
}
