using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Data;
using NovinERP.Application.Reports;
using NovinERP.Contracts;

namespace NovinERP.Server.Endpoints;

public static class DataEndpoints
{
    /// <summary>API عمومی مبتنی بر متادیتا برای بیش از ۶۰ موجودیت + گزارش‌ها + ورود/خروج داده.</summary>
    public static RouteGroupBuilder MapDataEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/data").WithTags("داده‌های عمومی (CRUD / Import / Export)").RequireAuthorization();

        g.MapGet("/metadata", (EntityRegistry registry, ICurrentUser user) =>
            registry.All.Where(d => user.HasPermission(d.ViewPermission)).OrderBy(d => d.Module).ThenBy(d => d.Title)
                .Select(d => d.ToDto(registry.RouteOf)).ToList())
            .WithSummary("فهرست موجودیت‌ها و فیلدها برای ساخت خودکار فرم و جدول");

        g.MapGet("/{route}", (string route, int? page, int? pageSize, string? search, string? sortBy, bool? descending, string? filter,
                EntityCrudService crud, CancellationToken ct) =>
            crud.QueryAsync(crud.Describe(route), new QueryRequest
            {
                Page = page ?? 1, PageSize = pageSize ?? 50, Search = search, SortBy = sortBy, Descending = descending ?? false, Filter = filter
            }, ct));

        g.MapGet("/{route}/lookup", (string route, string? search, EntityCrudService crud, CancellationToken ct) =>
            crud.LookupAsync(crud.Describe(route), search, 50, ct));

        g.MapGet("/{route}/export", async (string route, string? format, string? search, string? filter, DataTransferService s, CancellationToken ct) =>
        {
            var (content, type, name) = await s.ExportAsync(route, (format ?? "xlsx").ToLowerInvariant(), search, filter, ct);
            return Results.File(content, type, name);
        }).WithSummary("خروجی xlsx | csv | json | xml | pdf | html");

        g.MapGet("/{route}/template", (string route, DataTransferService s) =>
            Results.File(s.Template(route), ReportService.ContentTypeOf("xlsx"), $"{route}-template.xlsx"));

        g.MapPost("/{route}/import", async (string route, IFormFile file, DataTransferService s, CancellationToken ct) =>
        {
            await using var stream = file.OpenReadStream();
            return await s.ImportAsync(route, stream, file.FileName, ct);
        }).DisableAntiforgery().WithSummary("ورود داده از xlsx | csv | json | xml (Upsert بر اساس کد/شماره)");

        g.MapGet("/{route}/{id}", async (string route, string id, EntityCrudService crud, CancellationToken ct) =>
        {
            var d = crud.Describe(route);
            var entity = await crud.FindAsync(d, id, ct);
            return entity is null ? Results.NotFound() : Results.Ok((await crud.ToRowsAsync(d, [entity], ct))[0]);
        });

        g.MapPost("/{route}", async (string route, [FromBody] Dictionary<string, JsonElement> body, EntityCrudService crud, CancellationToken ct) =>
        {
            var d = crud.Describe(route);
            var entity = await crud.CreateAsync(d, body.ToDictionary(k => k.Key, k => (object?)k.Value, StringComparer.OrdinalIgnoreCase), ct);
            return Results.Ok((await crud.ToRowsAsync(d, [entity], ct))[0]);
        });

        g.MapPut("/{route}/{id}", async (string route, string id, [FromBody] Dictionary<string, JsonElement> body, EntityCrudService crud, CancellationToken ct) =>
        {
            var d = crud.Describe(route);
            var entity = await crud.UpdateAsync(d, id, body.ToDictionary(k => k.Key, k => (object?)k.Value, StringComparer.OrdinalIgnoreCase), ct);
            return Results.Ok((await crud.ToRowsAsync(d, [entity], ct))[0]);
        });

        g.MapDelete("/{route}/{id}", async (string route, string id, EntityCrudService crud, CancellationToken ct) =>
        {
            await crud.DeleteAsync(crud.Describe(route), id, ct);
            return Results.Ok(OperationResult.Ok("حذف شد."));
        });

        var r = api.MapGroup("/reports").WithTags("گزارش‌ها").RequireAuthorization();
        r.MapGet("/", (ReportService s) => s.List());
        r.MapPost("/run", ([FromBody] ReportRunRequest req, ReportService s, CancellationToken ct) => s.RunAsync(req, ct));
        r.MapPost("/export", async (string? format, [FromBody] ReportRunRequest req, ReportService s, CancellationToken ct) =>
        {
            var (content, type, name) = await s.ExportAsync(req, (format ?? "xlsx").ToLowerInvariant(), ct);
            return Results.File(content, type, name);
        });
        r.MapGet("/{key}/export", async (string key, string? format, string? from, string? to, HttpContext http, ReportService s, CancellationToken ct) =>
        {
            var p = http.Request.Query.ToDictionary(q => q.Key, q => (string?)q.Value.ToString());
            var (content, type, name) = await s.ExportAsync(new ReportRunRequest(key, p), (format ?? "xlsx").ToLowerInvariant(), ct);
            return Results.File(content, type, name);
        }).WithSummary("دانلود مستقیم گزارش (مناسب Power BI / Excel Web Query)");
        return api;
    }
}
