using System.Globalization;
using NovinERP.Application.Abstractions;
using NovinERP.Contracts;

namespace NovinERP.Application.Reports;

/// <summary>تعریف یک گزارش قابل اجرا از همهٔ کلاینت‌ها (وب، دسکتاپ، اندروید، API و زمان‌بند).</summary>
public interface IReport
{
    ReportDefinitionDto Definition { get; }
    string Permission => Permissions.Reports.View;
    Task<ReportResultDto> RunAsync(ReportParameters p, CancellationToken ct);
}

public sealed class ReportParameters(IReadOnlyDictionary<string, string?> values)
{
    public string? this[string key] => values.TryGetValue(key, out var v) ? v : null;

    public DateTime From => ParseDate("from") ?? PersianDate.ToUtc(PersianDate.ToLocal(DateTime.UtcNow).Date.AddDays(-30));
    public DateTime To => ParseDate("to") is { } d ? (d.TimeOfDay == TimeSpan.Zero ? d.AddDays(1) : d) : DateTime.UtcNow;

    public DateTime? ParseDate(string key)
    {
        var v = this[key];
        if (string.IsNullOrWhiteSpace(v)) return null;
        if (PersianDate.TryParseShamsi(v, out var sh)) return PersianDate.ToUtc(sh);
        return DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt)
            ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : null;
    }

    public Guid? Guid(string key) => System.Guid.TryParse(this[key], out var g) ? g : null;
    public int Int(string key, int fallback) => int.TryParse(this[key], out var i) ? i : fallback;
}

/// <summary>سازنده روان برای تعریف ستون‌ها و ردیف‌های گزارش.</summary>
public sealed class ReportBuilder(string key, string title)
{
    private readonly List<ReportColumnDto> _columns = [];
    private readonly List<Dictionary<string, object?>> _rows = [];
    private readonly Dictionary<string, string> _summary = [];
    private string? _chartType, _chartLabel;
    private List<string>? _chartValues;

    public ReportBuilder Col(string key, string title, string type = "string", string? format = null, bool sum = false)
    {
        _columns.Add(new ReportColumnDto(key, title, type, format, sum));
        return this;
    }

    public ReportBuilder Row(params (string Key, object? Value)[] cells)
    {
        _rows.Add(cells.ToDictionary(c => c.Key, c => c.Value));
        return this;
    }

    public ReportBuilder Rows<T>(IEnumerable<T> items, Func<T, Dictionary<string, object?>> map)
    {
        _rows.AddRange(items.Select(map));
        return this;
    }

    public ReportBuilder Chart(string type, string labelColumn, params string[] valueColumns)
    {
        _chartType = type;
        _chartLabel = labelColumn;
        _chartValues = [.. valueColumns];
        return this;
    }

    public ReportBuilder Summary(string title, object? value)
    {
        _summary[title] = value switch
        {
            decimal d => d.ToString("#,0.##", CultureInfo.InvariantCulture),
            double d => d.ToString("#,0.##", CultureInfo.InvariantCulture),
            _ => value?.ToString() ?? ""
        };
        return this;
    }

    public ReportResultDto Build()
    {
        foreach (var c in _columns.Where(c => c.Sum))
        {
            var total = _rows.Sum(r => r.TryGetValue(c.Key, out var v) && v is not null ? Convert.ToDouble(v, CultureInfo.InvariantCulture) : 0);
            _summary.TryAdd("جمع " + c.Title, total.ToString("#,0.##", CultureInfo.InvariantCulture));
        }
        return new ReportResultDto(key, title, DateTime.UtcNow, _columns, _rows, _chartType, _chartLabel, _chartValues,
            _summary.Count == 0 ? null : _summary);
    }
}

public sealed class ReportService(IEnumerable<IReport> reports, ICurrentUser user, ITabularExporter exporter)
{
    private readonly Dictionary<string, IReport> _reports = reports.ToDictionary(r => r.Definition.Key, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<ReportDefinitionDto> List() =>
        _reports.Values.Where(r => user.HasPermission(r.Permission)).Select(r => r.Definition)
            .OrderBy(d => d.Category).ThenBy(d => d.Title).ToList();

    public async Task<ReportResultDto> RunAsync(ReportRunRequest request, CancellationToken ct = default)
    {
        if (!_reports.TryGetValue(request.Key, out var report)) throw new NotFoundException("گزارش", request.Key);
        if (!user.HasPermission(report.Permission)) throw new ForbiddenException();
        return await report.RunAsync(new ReportParameters(request.Parameters ?? []), ct);
    }

    public async Task<(byte[] Content, string ContentType, string FileName)> ExportAsync(ReportRunRequest request, string format, CancellationToken ct = default)
    {
        if (!user.HasPermission(Permissions.Reports.Export)) throw new ForbiddenException();
        var result = await RunAsync(request, ct);
        var bytes = exporter.Export(result.Title, result.Columns, result.Rows, format, result.Summary);
        return (bytes, ContentTypeOf(format), $"{result.Key}-{DateTime.UtcNow.ToShamsi().Replace("/", "")}.{format}");
    }

    public static string ContentTypeOf(string format) => format.ToLowerInvariant() switch
    {
        "xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "csv" => "text/csv; charset=utf-8",
        "json" => "application/json",
        "xml" => "application/xml",
        "pdf" => "application/pdf",
        "html" => "text/html; charset=utf-8",
        _ => "application/octet-stream"
    };
}
