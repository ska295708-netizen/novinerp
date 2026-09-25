using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.Platform;

namespace NovinERP.Application.Common;

public static class EnumExtensions
{
    private static readonly ConcurrentDictionary<Enum, string> Cache = new();

    /// <summary>عنوان فارسی مقدار enum از روی [Display(Name)].</summary>
    public static string Title(this Enum value) => Cache.GetOrAdd(value, v =>
    {
        var member = v.GetType().GetMember(v.ToString()).FirstOrDefault();
        return member?.GetCustomAttribute<DisplayAttribute>()?.GetName() ?? v.ToString();
    });

    public static IReadOnlyList<LookupItem> ToLookup(Type enumType) =>
        Enum.GetValues(enumType).Cast<Enum>()
            .Select(e => new LookupItem(Guid.Empty, e.Title()) )
            .ToList();

    public static T ParseEnum<T>(string? value, T fallback) where T : struct, Enum =>
        Enum.TryParse<T>(value, true, out var r) ? r : fallback;

    public static string SeverityColor(Severity s) => s switch
    {
        Severity.Critical => "#d32f2f",
        Severity.Major => "#f57c00",
        Severity.Minor => "#fbc02d",
        _ => "#1976d2"
    };

    public static string StateColor(MachineState s) => s switch
    {
        MachineState.Running => "#2e7d32",
        MachineState.Idle => "#f9a825",
        MachineState.Down => "#c62828",
        MachineState.Alarm => "#d50000",
        MachineState.Setup => "#1565c0",
        MachineState.Maintenance => "#6a1b9a",
        MachineState.Offline => "#616161",
        _ => "#9e9e9e"
    };

    public static string StatusColor(WorkOrderStatus s) => s switch
    {
        WorkOrderStatus.Draft => "#9e9e9e",
        WorkOrderStatus.Planned => "#1976d2",
        WorkOrderStatus.Released => "#0288d1",
        WorkOrderStatus.InProgress => "#2e7d32",
        WorkOrderStatus.OnHold => "#f57c00",
        WorkOrderStatus.Completed => "#00897b",
        WorkOrderStatus.Closed => "#455a64",
        WorkOrderStatus.Cancelled => "#c62828",
        _ => "#9e9e9e"
    };
}

/// <summary>شماره‌گذاری اسناد با پشتیبانی سال شمسی و کنترل هم‌زمانی.</summary>
public sealed class NumberingService(IAppDbContext db)
{
    private static readonly Dictionary<string, string> DefaultPrefixes = new()
    {
        ["WorkOrder"] = "WO", ["SalesOrder"] = "SO", ["PurchaseOrder"] = "PO", ["PurchaseRequest"] = "PR",
        ["Inventory"] = "IT", ["Inspection"] = "QC", ["Ncr"] = "NCR", ["Capa"] = "CAPA",
        ["Maintenance"] = "MO", ["Lot"] = "LOT", ["StockCount"] = "SC", ["Eco"] = "ECO",
        ["Journal"] = "JV", ["SalesInvoice"] = "SI", ["PurchaseInvoice"] = "PI", ["SalesReturn"] = "SR", ["PurchaseReturn"] = "PRT",
        ["Receipt"] = "RC", ["Payment"] = "PY"
    };

    public async Task<string> NextAsync(string documentType, CancellationToken ct = default)
    {
        var year = PersianDate.Year(PersianDate.ToLocal(DateTime.UtcNow));
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var seq = await db.NumberSequences.FirstOrDefaultAsync(s => s.DocumentType == documentType, ct);
            if (seq is null)
            {
                seq = new NumberSequence
                {
                    DocumentType = documentType,
                    Prefix = DefaultPrefixes.GetValueOrDefault(documentType, documentType.ToUpperInvariant()[..Math.Min(4, documentType.Length)]),
                    CurrentYear = year
                };
                db.NumberSequences.Add(seq);
            }
            if (seq.IncludeYear && seq.CurrentYear != year)
            {
                seq.CurrentYear = year;
                seq.LastNumber = 0;
            }
            seq.LastNumber++;
            seq.Version = Guid.NewGuid();
            try
            {
                await db.SaveChangesAsync(ct);
                var number = seq.LastNumber.ToString().PadLeft(seq.Padding, '0');
                return seq.IncludeYear ? $"{seq.Prefix}-{seq.CurrentYear}-{number}" : $"{seq.Prefix}-{number}";
            }
            catch (DbUpdateConcurrencyException ex)
            {
                foreach (var entry in ex.Entries) await entry.ReloadAsync(ct);
            }
        }
        throw new BusinessException("امکان تولید شماره سند وجود ندارد؛ لطفاً دوباره تلاش کنید.");
    }
}

/// <summary>ایجاد اعلان داخلی و ارسال بلادرنگ.</summary>
public sealed class NotificationService(IAppDbContext db, ILiveNotifier live)
{
    public async Task NotifyAsync(string title, string? body, NotificationLevel level = NotificationLevel.Info,
        string? link = null, Guid? userId = null, string? role = null, CancellationToken ct = default)
    {
        var n = new Notification { Title = title, Body = body, Level = level, Link = link, UserId = userId, Role = role };
        db.Notifications.Add(n);
        await db.SaveChangesAsync(ct);
        await live.NotificationAsync(ToDto(n), userId);
    }

    public async Task<List<NotificationDto>> GetForUserAsync(Guid? userId, IReadOnlyList<string> roles, int take = 50, CancellationToken ct = default)
    {
        var list = await db.Notifications.AsNoTracking()
            .Where(n => n.UserId == null || n.UserId == userId)
            .Where(n => n.Role == null || roles.Contains(n.Role))
            .OrderByDescending(n => n.CreatedAt).Take(take).ToListAsync(ct);
        return list.Select(ToDto).ToList();
    }

    public async Task MarkReadAsync(Guid id, CancellationToken ct = default)
    {
        var n = await db.Notifications.FindAsync([id], ct);
        if (n is null) return;
        n.IsRead = true;
        await db.SaveChangesAsync(ct);
    }

    public static NotificationDto ToDto(Notification n) =>
        new(n.Id, n.Title, n.Body, n.Level.ToString(), n.Link, n.CreatedAt, n.IsRead);
}
