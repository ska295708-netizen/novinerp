using System.Diagnostics;
using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NovinERP.Application.Abstractions;
using NovinERP.Domain.Platform;
using NovinERP.Infrastructure.Persistence;

namespace NovinERP.Infrastructure.Integration;

public sealed record IntegrationEvent(string Name, object Payload, DateTime Timestamp);

/// <summary>صف درون‌حافظه‌ای رویدادها؛ انتشار بدون تأخیر در مسیر درخواست کاربر.</summary>
public sealed class IntegrationEventQueue
{
    private readonly Channel<IntegrationEvent> _channel = Channel.CreateBounded<IntegrationEvent>(new BoundedChannelOptions(10_000)
    {
        FullMode = BoundedChannelFullMode.DropOldest
    });

    public ChannelReader<IntegrationEvent> Reader => _channel.Reader;
    public bool TryWrite(IntegrationEvent e) => _channel.Writer.TryWrite(e);
}

public sealed class IntegrationEventPublisher(IntegrationEventQueue queue) : IIntegrationEventPublisher
{
    public Task PublishAsync(string eventName, object payload, CancellationToken ct = default)
    {
        queue.TryWrite(new IntegrationEvent(eventName, payload, DateTime.UtcNow));
        return Task.CompletedTask;
    }
}

/// <summary>
/// ارسال وب‌هوک به سیستم‌های بیرونی با امضای HMAC-SHA256 (هدر X-Novin-Signature)،
/// تلاش مجدد با تأخیر نمایی، غیرفعال‌سازی خودکار پس از خطاهای متوالی و ثبت کامل در لاگ یکپارچه‌سازی.
/// </summary>
public sealed class WebhookDispatcher(IntegrationEventQueue queue, IServiceScopeFactory scopes, IHttpClientFactory httpFactory, ILogger<WebhookDispatcher> logger)
    : BackgroundService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var evt in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await DispatchAsync(evt, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Webhook dispatch failed for {Event}", evt.Name);
            }
        }
    }

    private async Task DispatchAsync(IntegrationEvent evt, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        using var work = await scope.ServiceProvider.GetRequiredService<MaintenanceGate>().BeginWorkAsync(ct);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AuditEnabled = false;
        var subs = (await db.WebhookSubscriptions.Where(w => w.IsActive).ToListAsync(ct)).Where(w => w.Handles(evt.Name)).ToList();
        if (subs.Count == 0) return;

        var body = JsonSerializer.Serialize(new { @event = evt.Name, timestamp = evt.Timestamp, data = evt.Payload, source = "NovinERP" }, Json);
        var client = httpFactory.CreateClient("webhooks");
        foreach (var sub in subs)
        {
            var sw = Stopwatch.StartNew();
            int? status = null;
            string? error = null;
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, sub.Url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                    req.Headers.Add("X-Novin-Event", evt.Name);
                    req.Headers.Add("X-Novin-Delivery", Guid.NewGuid().ToString());
                    if (!string.IsNullOrEmpty(sub.Secret))
                        req.Headers.Add("X-Novin-Signature", "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(sub.Secret), Encoding.UTF8.GetBytes(body))).ToLowerInvariant());
                    using var res = await client.SendAsync(req, ct);
                    status = (int)res.StatusCode;
                    if (res.IsSuccessStatusCode) { error = null; break; }
                    error = $"HTTP {status}";
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                {
                    error = ex.Message;
                }
                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), ct);
            }
            sub.FailureCount = error is null ? 0 : sub.FailureCount + 1;
            if (sub.FailureCount >= 20) sub.IsActive = false;
            db.IntegrationLogs.Add(new IntegrationLog
            {
                Direction = "Outbound", Channel = "Webhook:" + sub.Name, Event = evt.Name, Target = sub.Url, Success = error is null,
                StatusCode = status, DurationMs = sw.ElapsedMilliseconds, Payload = body.Length > 8000 ? body[..8000] : body, Error = error
            });
        }
        await db.SaveChangesAsync(ct);
    }
}

public sealed class NotificationChannelsOptions
{
    public string? SmtpHost { get; set; }
    public int SmtpPort { get; set; } = 587;
    public string? SmtpUser { get; set; }
    public string? SmtpPassword { get; set; }
    public string SmtpFrom { get; set; } = "noreply@novinerp.local";
    public bool SmtpSsl { get; set; } = true;

    /// <summary>آدرس سرویس پیامک (سازگار با اکثر پنل‌های ایرانی)؛ پارامترهای {to} و {message} جایگزین می‌شوند.</summary>
    public string? SmsUrlTemplate { get; set; }
}

/// <summary>ارسال ایمیل (SMTP) و پیامک (HTTP) برای آلارم‌ها و گزارش‌های زمان‌بندی‌شده.</summary>
public sealed class ExternalNotifier(IOptions<NotificationChannelsOptions> options, IHttpClientFactory http, ILogger<ExternalNotifier> logger) : IExternalNotifier
{
    public async Task SendAsync(string recipients, string subject, string body, CancellationToken ct = default)
    {
        var o = options.Value;
        foreach (var r in recipients.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                if (r.Contains('@'))
                {
                    if (string.IsNullOrWhiteSpace(o.SmtpHost)) { logger.LogInformation("Email to {To} skipped (SMTP not configured): {Subject}", r, subject); continue; }
                    using var smtp = new SmtpClient(o.SmtpHost, o.SmtpPort) { EnableSsl = o.SmtpSsl };
                    if (!string.IsNullOrEmpty(o.SmtpUser)) smtp.Credentials = new NetworkCredential(o.SmtpUser, o.SmtpPassword);
                    using var msg = new MailMessage(o.SmtpFrom, r, subject, $"<div dir=\"rtl\" style=\"font-family:Tahoma\">{WebUtility.HtmlEncode(body)}</div>") { IsBodyHtml = true };
                    await smtp.SendMailAsync(msg, ct);
                }
                else if (!string.IsNullOrWhiteSpace(o.SmsUrlTemplate))
                {
                    var url = o.SmsUrlTemplate.Replace("{to}", Uri.EscapeDataString(r)).Replace("{message}", Uri.EscapeDataString($"{subject}\n{body}"));
                    await http.CreateClient("sms").GetAsync(url, ct);
                }
            }
            catch (Exception ex) when (ex is SmtpException or HttpRequestException or InvalidOperationException)
            {
                logger.LogWarning(ex, "Failed to notify {Recipient}", r);
            }
        }
    }
}
