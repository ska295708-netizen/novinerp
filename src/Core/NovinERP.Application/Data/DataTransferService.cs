using Microsoft.EntityFrameworkCore;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Reports;
using NovinERP.Contracts;
using NovinERP.Domain.Platform;

namespace NovinERP.Application.Data;

/// <summary>ورود و خروج داده برای همه موجودیت‌ها با قالب‌های Excel، CSV، JSON، XML و PDF.</summary>
public sealed class DataTransferService(EntityCrudService crud, ITabularExporter exporter, ITabularImporter importer,
    IAppDbContext db, ICurrentUser user)
{
    public async Task<(byte[] Content, string ContentType, string FileName)> ExportAsync(string route, string format, string? search, string? filter, CancellationToken ct = default)
    {
        if (!user.HasPermission(Permissions.Integration.Export) && !user.HasPermission(Permissions.Reports.Export)) throw new ForbiddenException();
        var d = crud.Describe(route);
        var items = await crud.GetAllAsync(d, search, filter, ct);
        var rows = await crud.ToRowsAsync(d, items, ct);
        var fields = d.Fields.Where(f => f.Name != "Id" || format is "json" or "xml").ToList();
        var columns = fields.Select(f => new ReportColumnDto(f.Name, f.Title, f.Kind)).ToList();

        // در خروجی‌های انسانی (Excel/PDF/CSV) متن ارجاع‌ها و عنوان enumها جایگزین شناسه می‌شود
        var human = format is "xlsx" or "pdf" or "csv" or "html";
        var outRows = rows.Select(r => fields.ToDictionary(f => f.Name, f =>
            human && r.TryGetValue(f.Name + "__text", out var t) && t is not null ? t : r.GetValueOrDefault(f.Name))).ToList();

        db.AuditLogs.Add(new AuditLog { UserName = user.UserName, Action = "Export", EntityName = d.Type.Name, Changes = $"{{\"format\":\"{format}\",\"rows\":{outRows.Count}}}", IpAddress = user.IpAddress });
        await db.SaveChangesAsync(ct);

        var bytes = exporter.Export(d.Title, columns, outRows, format);
        return (bytes, ReportService.ContentTypeOf(format), $"{d.Route}-{DateTime.UtcNow.ToShamsi().Replace("/", "")}.{format}");
    }

    /// <summary>فایل الگوی خالی Excel با ستون‌های فارسی برای ورود داده.</summary>
    public byte[] Template(string route)
    {
        var d = crud.Describe(route);
        var columns = d.Fields.Where(f => !f.ReadOnly).Select(f => new ReportColumnDto(f.Name, f.Title + (f.Required ? " *" : ""), f.Kind)).ToList();
        return exporter.Export(d.Title, columns, [], "xlsx");
    }

    public async Task<ImportResultDto> ImportAsync(string route, Stream stream, string fileName, CancellationToken ct = default)
    {
        if (!user.HasPermission(Permissions.Integration.Import)) throw new ForbiddenException();
        var d = crud.Describe(route);
        crud.EnsureCanEdit(d);
        if (!d.AllowImport) throw new BusinessException($"ورود داده برای «{d.Title}» مجاز نیست.");

        var rows = importer.Read(stream, fileName);
        // نگاشت ستون‌ها: هم نام انگلیسی و هم عنوان فارسی پذیرفته می‌شود
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in d.Fields)
        {
            map[f.Name] = f.Name;
            map[f.Title] = f.Name;
            map[f.Title + " *"] = f.Name;
        }

        int inserted = 0, updated = 0, failed = 0, rowNo = 1;
        var errors = new List<string>();
        foreach (var raw in rows)
        {
            rowNo++;
            var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in raw)
                if (map.TryGetValue(k.Trim(), out var prop) && !prop.EndsWith("__text")) values[prop] = v;
            if (values.Count == 0) continue;
            try
            {
                var (isNew, _) = await crud.UpsertAsync(d, values, ct);
                if (isNew) inserted++; else updated++;
            }
            catch (Exception ex) when (ex is BusinessException or NotFoundException or DbUpdateException or FormatException or InvalidCastException)
            {
                failed++;
                if (errors.Count < 100) errors.Add($"ردیف {rowNo}: {ex.Message}");
                db.ChangeTrackerClear();
            }
        }
        db.AuditLogs.Add(new AuditLog { UserName = user.UserName, Action = "Import", EntityName = d.Type.Name,
            Changes = $"{{\"file\":\"{fileName}\",\"inserted\":{inserted},\"updated\":{updated},\"failed\":{failed}}}", IpAddress = user.IpAddress });
        await db.SaveChangesAsync(ct);
        return new ImportResultDto(rows.Count, inserted, updated, failed, errors);
    }
}

public static class DbContextExtensions
{
    public static void ChangeTrackerClear(this IAppDbContext db)
    {
        if (db is DbContext ctx) ctx.ChangeTracker.Clear();
    }
}
