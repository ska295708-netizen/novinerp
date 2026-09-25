using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using NovinERP.Infrastructure;
using NovinERP.Infrastructure.Persistence;

namespace NovinERP.Migrations.SqlServer;

/// <summary>سازنده DbContext برای ابزار dotnet-ef (ایجاد مایگریشن بدون اجرای سرور).</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        DependencyInjection.ConfigureProvider(builder, new DatabaseOptions
        {
            Provider = "SqlServer",
            ConnectionString = Environment.GetEnvironmentVariable("NOVIN_DESIGN_CONNECTION") ?? "Server=localhost;Database=novinerp;Trusted_Connection=True;TrustServerCertificate=True"
        });
        return new AppDbContext(builder.Options);
    }
}
