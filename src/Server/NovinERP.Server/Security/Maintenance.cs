using NovinERP.Application.Abstractions;

namespace NovinERP.Server.Security;

/// <summary>
/// در حالت نگهداری (بازیابی پشتیبان) درخواست‌های جدید API و صفحات با کد 503 رد می‌شوند
/// تا در حین جایگزینی پایگاه داده چیزی نوشته نشود. فایل‌های ایستا، اتصال‌های Blazor و /health آزادند.
/// </summary>
public sealed class MaintenanceMiddleware(RequestDelegate next, MaintenanceGate gate)
{
    private static readonly string[] OpenPrefixes = ["/_blazor", "/_framework", "/_content", "/health", "/hubs"];

    public async Task InvokeAsync(HttpContext ctx)
    {
        if (!gate.IsActive || IsOpen(ctx.Request.Path))
        {
            await next(ctx);
            return;
        }
        var message = gate.Message ?? "سامانه در حال نگهداری است.";
        ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        ctx.Response.Headers.RetryAfter = "30";
        if (ctx.Request.Path.StartsWithSegments("/api"))
        {
            await Results.Problem(title: message, detail: message, statusCode: 503).ExecuteAsync(ctx);
            return;
        }
        ctx.Response.ContentType = "text/html; charset=utf-8";
        await ctx.Response.WriteAsync($$"""
            <!DOCTYPE html><html lang="fa" dir="rtl"><head><meta charset="utf-8"><meta http-equiv="refresh" content="15">
            <title>در حال نگهداری | نوین ERP</title></head>
            <body style="font-family:Vazirmatn,Tahoma,sans-serif;background:#f4f6fa;display:flex;align-items:center;justify-content:center;height:100vh;margin:0">
            <div style="background:#fff;padding:32px 40px;border-radius:12px;box-shadow:0 2px 12px #0001;text-align:center;max-width:480px">
            <h2 style="margin-top:0">🛠️ سامانه در حال نگهداری است</h2><p>{{System.Net.WebUtility.HtmlEncode(message)}}</p>
            <p style="color:#777">این صفحه به صورت خودکار بازخوانی می‌شود.</p></div></body></html>
            """);
    }

    private static bool IsOpen(PathString path) =>
        OpenPrefixes.Any(p => path.StartsWithSegments(p)) || Path.HasExtension(path.Value);
}
