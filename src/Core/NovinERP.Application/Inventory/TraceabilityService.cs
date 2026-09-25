using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Contracts;
using NovinERP.Domain.Inventory;

namespace NovinERP.Application.Inventory;

/// <summary>ردیابی کامل بچ (Genealogy): پسرو (از محصول به مواد اولیه و تأمین‌کننده) و پیشرو (از مواد به محصولات).</summary>
public sealed class TraceabilityService(IAppDbContext db)
{
    public async Task<TraceNodeDto?> TraceAsync(string lotNumber, bool backward, CancellationToken ct = default)
    {
        var lot = await db.Lots.AsNoTracking().Include(l => l.Item).FirstOrDefaultAsync(l => l.LotNumber == lotNumber, ct);
        if (lot is null) return null;
        var links = await db.LotGenealogies.AsNoTracking().ToListAsync(ct);
        var lotIds = links.SelectMany(l => new[] { l.ParentLotId, l.ChildLotId }).Append(lot.Id).Distinct().ToList();
        var lots = await db.Lots.AsNoTracking().Include(l => l.Item).Where(l => lotIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        var woIds = lots.Values.Where(l => l.WorkOrderId.HasValue).Select(l => l.WorkOrderId!.Value).ToList();
        var wos = await db.WorkOrders.AsNoTracking().Where(w => woIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, w => w.Number, ct);
        var supIds = lots.Values.Where(l => l.SupplierId.HasValue).Select(l => l.SupplierId!.Value).ToList();
        var sups = await db.Suppliers.AsNoTracking().Where(s => supIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);

        TraceNodeDto Build(Lot l, decimal qty, HashSet<Guid> visited)
        {
            var children = new List<TraceNodeDto>();
            if (visited.Add(l.Id))
            {
                var next = backward
                    ? links.Where(x => x.ParentLotId == l.Id).Select(x => (x.ChildLotId, x.Quantity))
                    : links.Where(x => x.ChildLotId == l.Id).Select(x => (x.ParentLotId, x.Quantity));
                foreach (var (id, q) in next.GroupBy(x => x.Item1).Select(g => (g.Key, g.Sum(x => x.Item2))))
                    if (lots.TryGetValue(id, out var nl)) children.Add(Build(nl, q, visited));
            }
            return new TraceNodeDto(l.Id, l.LotNumber, l.Item?.Code ?? "", l.Item?.Name ?? "", qty,
                l.WorkOrderId.HasValue ? wos.GetValueOrDefault(l.WorkOrderId.Value) : null,
                l.SupplierId.HasValue ? sups.GetValueOrDefault(l.SupplierId.Value) : null, l.ManufactureDate, children);
        }

        var onHand = await db.StockBalances.Where(b => b.LotId == lot.Id).SumAsync(b => (decimal?)b.Quantity, ct) ?? 0;
        return Build(lot, onHand, []);
    }
}
