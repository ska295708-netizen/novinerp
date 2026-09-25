using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using Microsoft.JSInterop;
using MudBlazor;
using NovinERP.Contracts;

namespace NovinERP.Server.Components.Shared;

public static class AppTheme
{
    public static readonly MudTheme Theme = new()
    {
        PaletteLight = new PaletteLight
        {
            Primary = "#1d4ed8",
            Secondary = "#7c3aed",
            Tertiary = "#0891b2",
            Info = "#0284c7",
            Success = "#16a34a",
            Warning = "#ea580c",
            Error = "#dc2626",
            AppbarBackground = "#0f172a",
            AppbarText = "#f8fafc",
            DrawerBackground = "#ffffff",
            DrawerText = "#1e293b",
            DrawerIcon = "#475569",
            Background = "#f1f5f9",
            Surface = "#ffffff",
            TextPrimary = "#0f172a",
            TextSecondary = "#475569",
            ActionDefault = "#475569",
            LinesDefault = "#e2e8f0",
            TableLines = "#e2e8f0",
            Divider = "#e2e8f0"
        },
        PaletteDark = new PaletteDark
        {
            Primary = "#60a5fa",
            Secondary = "#a78bfa",
            Tertiary = "#22d3ee",
            Info = "#38bdf8",
            Success = "#4ade80",
            Warning = "#fb923c",
            Error = "#f87171",
            AppbarBackground = "#020617",
            Background = "#0b1220",
            Surface = "#111a2e",
            DrawerBackground = "#0f172a",
            DrawerText = "#cbd5e1",
            DrawerIcon = "#94a3b8",
            TextPrimary = "#e2e8f0",
            TextSecondary = "#94a3b8",
            LinesDefault = "#1e293b",
            TableLines = "#1e293b",
            Divider = "#1e293b"
        },
        Typography = new Typography
        {
            Default = new DefaultTypography { FontFamily = ["Vazirmatn", "Tahoma", "sans-serif"], FontSize = ".875rem" },
            H1 = new H1Typography { FontFamily = ["Vazirmatn"], FontWeight = "800" },
            H2 = new H2Typography { FontFamily = ["Vazirmatn"], FontWeight = "800" },
            H3 = new H3Typography { FontFamily = ["Vazirmatn"], FontWeight = "700" },
            H4 = new H4Typography { FontFamily = ["Vazirmatn"], FontWeight = "700" },
            H5 = new H5Typography { FontFamily = ["Vazirmatn"], FontWeight = "700" },
            H6 = new H6Typography { FontFamily = ["Vazirmatn"], FontWeight = "700" },
            Subtitle1 = new Subtitle1Typography { FontFamily = ["Vazirmatn"] },
            Subtitle2 = new Subtitle2Typography { FontFamily = ["Vazirmatn"], FontWeight = "600" },
            Body1 = new Body1Typography { FontFamily = ["Vazirmatn"] },
            Body2 = new Body2Typography { FontFamily = ["Vazirmatn"] },
            Button = new ButtonTypography { FontFamily = ["Vazirmatn"], FontWeight = "600", TextTransform = "none" },
            Caption = new CaptionTypography { FontFamily = ["Vazirmatn"] },
            Overline = new OverlineTypography { FontFamily = ["Vazirmatn"] }
        },
        LayoutProperties = new LayoutProperties { DefaultBorderRadius = "10px", DrawerWidthRight = "270px", DrawerWidthLeft = "270px" }
    };

    public static readonly CultureInfo Persian = CreatePersian();

    /// <summary>فرهنگ فارسی با تقویم شمسی و قالب عددی لاتین (برای ورود داده عددی بدون ابهام ممیز).</summary>
    private static CultureInfo CreatePersian()
    {
        var c = new CultureInfo("fa-IR");
        try { c.DateTimeFormat.Calendar = new PersianCalendar(); } catch (ArgumentOutOfRangeException) { }
        c.NumberFormat = (NumberFormatInfo)CultureInfo.InvariantCulture.NumberFormat.Clone();
        return c;
    }
}

/// <summary>نگاشت نام آیکن (snake_case) به آیکن‌های SVG متریال MudBlazor.</summary>
public static class IconMap
{
    private static readonly ConcurrentDictionary<string, string> Cache = new();
    private static readonly Dictionary<string, string> Fields = typeof(Icons.Material.Filled)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f.FieldType == typeof(string))
        .GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => (string)g.First().GetValue(null)!, StringComparer.OrdinalIgnoreCase);

    public static string For(string? name) => string.IsNullOrWhiteSpace(name) ? Icons.Material.Filled.Circle : Cache.GetOrAdd(name, n =>
    {
        var pascal = string.Concat(n.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
        return Fields.GetValueOrDefault(pascal) ?? Fields.GetValueOrDefault(n) ?? Icons.Material.Filled.Circle;
    });
}

public static class Fmt
{
    public static string N(decimal v) => v.ToString("#,0.##", CultureInfo.InvariantCulture);
    public static string N(double v, int digits = 1) => v.ToString("#,0." + new string('#', digits), CultureInfo.InvariantCulture);
    public static string N(double? v, int digits = 1) => v.HasValue ? N(v.Value, digits) : "—";
    public static string Money(decimal v) => v.ToString("#,0", CultureInfo.InvariantCulture);
    public static string Pct(double v) => v.ToString("0.#", CultureInfo.InvariantCulture) + "٪";
    public static string Pct(decimal v) => v.ToString("0.#", CultureInfo.InvariantCulture) + "٪";
    public static string Date(DateTime? d) => d.ToShamsi();
    public static string DateTime(DateTime? d) => d.ToShamsiDateTime();
    public static string Time(DateTime? d) => d.HasValue ? PersianDate.ToLocal(d.Value).ToString("HH:mm:ss") : "";
    public static string Ago(DateTime? d) => d.HasValue ? PersianDate.Humanize(System.DateTime.UtcNow - d.Value) : "—";

    public static Color StateColor(string state) => state switch
    {
        "Running" => Color.Success,
        "Idle" => Color.Warning,
        "Down" or "Alarm" => Color.Error,
        "Setup" => Color.Info,
        "Maintenance" => Color.Secondary,
        _ => Color.Default
    };

    public static string StateHex(string state) => state switch
    {
        "Running" => "#16a34a",
        "Idle" => "#f59e0b",
        "Down" => "#dc2626",
        "Alarm" => "#b91c1c",
        "Setup" => "#0284c7",
        "Maintenance" => "#7c3aed",
        "Offline" => "#64748b",
        _ => "#94a3b8"
    };

    public static Color WoColor(string status) => status switch
    {
        "Draft" => Color.Default,
        "Planned" => Color.Info,
        "Released" => Color.Primary,
        "InProgress" => Color.Success,
        "OnHold" => Color.Warning,
        "Completed" => Color.Tertiary,
        "Closed" => Color.Dark,
        "Cancelled" => Color.Error,
        _ => Color.Default
    };

    public static Color SeverityColor(string s) => s switch
    {
        "Critical" => Color.Error,
        "Major" => Color.Warning,
        "Minor" => Color.Info,
        _ => Color.Default
    };

    public static Color OeeColor(double v) => v >= 85 ? Color.Success : v >= 65 ? Color.Warning : Color.Error;
    public static string OeeHex(double v) => v >= 85 ? "#16a34a" : v >= 65 ? "#f59e0b" : "#dc2626";
}

public static class JsExtensions
{
    public static async Task DownloadAsync(this IJSRuntime js, string fileName, byte[] content, string contentType = "application/octet-stream")
    {
        using var stream = new MemoryStream(content);
        using var streamRef = new DotNetStreamReference(stream);
        await js.InvokeVoidAsync("novin.downloadFile", fileName, contentType, streamRef);
    }
}
