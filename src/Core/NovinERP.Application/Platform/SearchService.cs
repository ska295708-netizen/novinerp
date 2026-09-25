using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Contracts;

namespace NovinERP.Application.Platform;

/// <summary>جست‌وجوی سراسری (Ctrl+K) روی کالا، دستور کار، ماشین، بچ، مشتری، پرسنل، NCR و تعمیرات.</summary>
public sealed class SearchService(IAppDbContext db, ICurrentUser user)
{
    public async Task<List<SearchResultDto>> SearchAsync(string q, CancellationToken ct = default)
    {
        var results = new List<SearchResultDto>();
        if (string.IsNullOrWhiteSpace(q) || q.Trim().Length < 2) return results;
        var s = q.NormalizePersian().ToLatinDigits();

        if (user.HasPermission(Permissions.MasterData.View))
        {
            results.AddRange((await db.Items.AsNoTracking().Where(i => i.Code.Contains(s) || i.Name.Contains(s) || i.Barcode == s).Take(8).ToListAsync(ct))
                .Select(i => new SearchResultDto("item", "کالا", i.Id, $"{i.Code} - {i.Name}", i.Barcode, $"/data/items?id={i.Id}", "inventory_2")));
            results.AddRange((await db.Machines.AsNoTracking().Where(i => i.Code.Contains(s) || i.Name.Contains(s)).Take(5).ToListAsync(ct))
                .Select(i => new SearchResultDto("machine", "ماشین", i.Id, $"{i.Code} - {i.Name}", i.Model, $"/machines/{i.Id}", "precision_manufacturing")));
            results.AddRange((await db.Customers.AsNoTracking().Where(i => i.Code.Contains(s) || i.Name.Contains(s)).Take(5).ToListAsync(ct))
                .Select(i => new SearchResultDto("customer", "مشتری", i.Id, i.Name, i.City, $"/data/customers?id={i.Id}", "groups")));
        }
        if (user.HasPermission(Permissions.Production.View))
            results.AddRange((await db.WorkOrders.AsNoTracking().Include(w => w.Item).Where(w => w.Number.Contains(s)).Take(8).ToListAsync(ct))
                .Select(w => new SearchResultDto("workorder", "دستور کار", w.Id, w.Number, w.Item?.Name, $"/work-orders/{w.Id}", "assignment")));
        if (user.HasPermission(Permissions.Inventory.View))
            results.AddRange((await db.Lots.AsNoTracking().Include(l => l.Item).Where(l => l.LotNumber.Contains(s)).Take(5).ToListAsync(ct))
                .Select(l => new SearchResultDto("lot", "بچ", l.Id, l.LotNumber, l.Item?.Name, $"/traceability?lot={Uri.EscapeDataString(l.LotNumber)}", "qr_code_2")));
        if (user.HasPermission(Permissions.HR.View))
            results.AddRange((await db.Employees.AsNoTracking().Where(e => e.Code.Contains(s) || e.FirstName.Contains(s) || e.LastName.Contains(s)).Take(5).ToListAsync(ct))
                .Select(e => new SearchResultDto("employee", "پرسنل", e.Id, e.FirstName + " " + e.LastName, e.JobTitle, $"/data/employees?id={e.Id}", "badge")));
        if (user.HasPermission(Permissions.Quality.View))
            results.AddRange((await db.NonConformances.AsNoTracking().Where(n => n.Number.Contains(s) || n.Title.Contains(s)).Take(5).ToListAsync(ct))
                .Select(n => new SearchResultDto("ncr", "عدم انطباق", n.Id, n.Number, n.Title, $"/data/ncrs?id={n.Id}", "report_problem")));
        if (user.HasPermission(Permissions.Maintenance.View))
            results.AddRange((await db.MaintenanceOrders.AsNoTracking().Where(n => n.Number.Contains(s) || n.Title.Contains(s)).Take(5).ToListAsync(ct))
                .Select(n => new SearchResultDto("maintenance", "تعمیرات", n.Id, n.Number, n.Title, $"/maintenance?id={n.Id}", "build")));
        return results;
    }
}
