using System.IO.Compression;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using ApexCharts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MudBlazor;
using MudBlazor.Services;
using NovinERP.Application;
using NovinERP.Application.Abstractions;
using NovinERP.Contracts;
using NovinERP.IIoT;
using NovinERP.Infrastructure;
using NovinERP.Infrastructure.Identity;
using NovinERP.Server.Components;
using NovinERP.Server.Endpoints;
using NovinERP.Server.Live;
using NovinERP.Server.Security;
using Scalar.AspNetCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// کلید امضای JWT پیش‌فرض عمومی است؛ در محیط عملیاتی باید تغییر کند وگرنه هر کسی می‌تواند توکن معتبر بسازد
var signingKey = builder.Configuration["Jwt:SigningKey"] ?? "";
if (!builder.Environment.IsDevelopment() && (signingKey.StartsWith("CHANGE-ME", StringComparison.Ordinal) || signingKey.Length < 32))
    throw new InvalidOperationException(
        "Jwt:SigningKey must be set to a private random value of at least 32 characters outside Development " +
        "(for example via the Jwt__SigningKey environment variable). / کلید Jwt:SigningKey را در محیط عملیاتی تنظیم کنید.");

// فرهنگ پیش‌فرض: فارسی با تقویم شمسی
System.Globalization.CultureInfo.DefaultThreadCurrentCulture = NovinERP.Server.Components.Shared.AppTheme.Persian;
System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = NovinERP.Server.Components.Shared.AppTheme.Persian;

// ------------------------------------------------------------------ Logging
builder.Host.UseSerilog((ctx, cfg) => cfg
    .ReadFrom.Configuration(ctx.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.File("logs/novinerp-.log", rollingInterval: RollingInterval.Day, retainedFileCountLimit: 30));

// ------------------------------------------------------------------ Core modules
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddIIoT(builder.Configuration);

// ------------------------------------------------------------------ Live (SignalR)
builder.Services.AddSignalR(o => o.MaximumReceiveMessageSize = 1024 * 1024)
    .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSingleton<LiveEventBus>();
builder.Services.AddSingleton<ILiveNotifier, SignalRLiveNotifier>();

// ------------------------------------------------------------------ Security
const string SmartScheme = "Smart";
builder.Services.AddAuthentication(o =>
    {
        o.DefaultScheme = SmartScheme;
        o.DefaultChallengeScheme = SmartScheme;
    })
    .AddPolicyScheme(SmartScheme, "JWT / API Key / Cookie", o => o.ForwardDefaultSelector = ctx =>
    {
        if (ctx.Request.Headers.ContainsKey(ApiKeyAuthenticationHandler.Header)) return ApiKeyAuthenticationHandler.Scheme;
        var auth = ctx.Request.Headers.Authorization.ToString();
        if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return JwtBearerDefaults.AuthenticationScheme;
        if (ctx.Request.Path.StartsWithSegments(LiveHub.Path) && ctx.Request.Query.ContainsKey("access_token")) return JwtBearerDefaults.AuthenticationScheme;
        return IdentityConstants.ApplicationScheme;
    })
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;
        o.Events = new JwtBearerEvents
        {
            OnMessageReceived = ctx =>
            {
                var token = ctx.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(token) && ctx.HttpContext.Request.Path.StartsWithSegments(LiveHub.Path)) ctx.Token = token;
                return Task.CompletedTask;
            }
        };
    })
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ApiKeyAuthenticationHandler.Scheme, null)
    .AddIdentityCookies(o => o.ApplicationCookie?.Configure(c =>
    {
        c.LoginPath = "/login";
        c.LogoutPath = "/account/logout";
        c.AccessDeniedPath = "/access-denied";
        c.ExpireTimeSpan = TimeSpan.FromHours(12);
        c.SlidingExpiration = true;
        c.Cookie.Name = "novinerp.auth";
        c.Events.OnRedirectToLogin = ctx =>
        {
            if (ctx.Request.Path.StartsWithSegments("/api")) { ctx.Response.StatusCode = 401; return Task.CompletedTask; }
            ctx.Response.Redirect(ctx.RedirectUri);
            return Task.CompletedTask;
        };
        c.Events.OnRedirectToAccessDenied = ctx =>
        {
            if (ctx.Request.Path.StartsWithSegments("/api")) { ctx.Response.StatusCode = 403; return Task.CompletedTask; }
            ctx.Response.Redirect(ctx.RedirectUri);
            return Task.CompletedTask;
        };
    }));
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IServiceProvider>((o, sp) =>
    {
        using var scope = sp.CreateScope();
        o.TokenValidationParameters = scope.ServiceProvider.GetRequiredService<TokenService>().ValidationParameters();
    });

builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
builder.Services.AddSingleton<IAuthorizationHandler, PermissionHandler>();
builder.Services.AddAuthorization();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<CircuitHandler, UserCircuitHandler>();

// محدودیت نرخ به تفکیک هر کلاینت (نه سراسری): ورود بر اساس IP، فرمان و ingest بر اساس کاربر/کلید API.
// با محدودیت سراسری، در شروع شیفت ورود همزمان چند ترمینال یا چند گیت‌وی با خطای 429 رد می‌شد.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    static string Ip(HttpContext c) => c.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    static string Client(HttpContext c) => c.User.Identity?.IsAuthenticated == true ? "user:" + c.User.Identity.Name : "ip:" + Ip(c);
    static RateLimitPartition<string> Window(string key, int permits) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromMinutes(1) });
    o.AddPolicy("login", c => Window(Ip(c), 30));
    o.AddPolicy("commands", c => Window(Client(c), 30));
    o.AddPolicy("ingest", c => Window(Client(c), 6000));
});

// پشت Reverse Proxy (Nginx/IIS): IP واقعی کلاینت برای محدودیت نرخ و ممیزی. پراکسی‌های محلی (loopback) به‌طور پیش‌فرض
// معتبرند؛ پراکسی‌های دیگر در ReverseProxy:KnownProxies (IP) یا ReverseProxy:KnownNetworks (CIDR) تعریف شوند.
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    foreach (var ip in builder.Configuration.GetSection("ReverseProxy:KnownProxies").Get<string[]>() ?? [])
        o.KnownProxies.Add(System.Net.IPAddress.Parse(ip));
    foreach (var net in builder.Configuration.GetSection("ReverseProxy:KnownNetworks").Get<string[]>() ?? [])
        o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(net));
});

builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
{
    var origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [];
    if (origins.Length == 0) p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod();
    else p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod().AllowCredentials();
}));

// ------------------------------------------------------------------ API
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
});
builder.Services.AddOpenApi(o => o.AddDocumentTransformer((doc, _, _) =>
{
    doc.Info.Title = "NovinERP API — نوین ERP";
    doc.Info.Description = "API کامل اتوماسیون تولید: MES، برنامه‌ریزی، انبار، کیفیت، نت، IIoT و کنترل از راه دور. احراز هویت: Bearer JWT یا هدر X-Api-Key.";
    doc.Info.Version = "v1";
    return Task.CompletedTask;
}));
builder.Services.AddProblemDetails();
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.Providers.Add<BrotliCompressionProvider>();
    o.Providers.Add<GzipCompressionProvider>();
    o.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(["application/json"]);
});
builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
builder.Services.AddHealthChecks().AddDbContextCheck<NovinERP.Infrastructure.Persistence.AppDbContext>("database");

// ------------------------------------------------------------------ Web UI
builder.Services.AddRazorComponents().AddInteractiveServerComponents(o => o.DetailedErrors = builder.Environment.IsDevelopment());
builder.Services.AddMudServices(c =>
{
    c.SnackbarConfiguration.PositionClass = Defaults.Classes.Position.BottomLeft;
    c.SnackbarConfiguration.PreventDuplicates = true;
    c.SnackbarConfiguration.VisibleStateDuration = 4000;
    c.SnackbarConfiguration.ShowCloseIcon = true;
});
builder.Services.AddApexCharts();

var app = builder.Build();

// ------------------------------------------------------------------ Database
await app.Services.InitializeDatabaseAsync();

// ------------------------------------------------------------------ Pipeline
app.UseForwardedHeaders();
// قبل از مدیریت خطا تا کد وضعیت نهایی (مثلاً 400 برای خطای اعتبارسنجی) ثبت شود، نه 500
app.UseSerilogRequestLogging(o => o.GetLevel = (ctx, _, ex) =>
    ctx.Response.StatusCode == 503 ? Serilog.Events.LogEventLevel.Warning :
    ex is not null || ctx.Response.StatusCode >= 500 ? Serilog.Events.LogEventLevel.Error :
    ctx.Request.Path.StartsWithSegments("/_blazor") || ctx.Request.Path.StartsWithSegments("/hubs") ? Serilog.Events.LogEventLevel.Verbose : Serilog.Events.LogEventLevel.Information);
app.UseExceptionHandler(new ExceptionHandlerOptions
{
    // خطاهای قابل‌انتظار (اعتبارسنجی، مجوز، یافت‌نشدن) در لاگ به عنوان خطای سرور ثبت نمی‌شوند
    SuppressDiagnosticsCallback = c => c.Exception is BusinessException or NotFoundException or ForbiddenException
        or DbUpdateConcurrencyException or BadHttpRequestException,
    ExceptionHandler = async ctx =>
    {
        var ex = ctx.Features.Get<IExceptionHandlerFeature>()?.Error;
        var (status, title) = ex switch
        {
            BusinessException => (400, ex.Message),
            NotFoundException => (404, ex.Message),
            ForbiddenException => (403, ex.Message),
            DbUpdateConcurrencyException => (409, "این رکورد هم‌زمان توسط کاربر دیگری تغییر کرده است؛ صفحه را بازخوانی کنید."),
            BadHttpRequestException b => (b.StatusCode, "درخواست نامعتبر: " + b.Message),
            _ => (500, "خطای داخلی سرور")
        };
        ctx.Response.StatusCode = status;
        await Results.Problem(title: title, detail: title, statusCode: status).ExecuteAsync(ctx);
    }
});
if (!app.Environment.IsDevelopment()) app.UseHsts();

app.UseRequestLocalization(new RequestLocalizationOptions
{
    DefaultRequestCulture = new Microsoft.AspNetCore.Localization.RequestCulture(NovinERP.Server.Components.Shared.AppTheme.Persian),
    SupportedCultures = [NovinERP.Server.Components.Shared.AppTheme.Persian],
    SupportedUICultures = [NovinERP.Server.Components.Shared.AppTheme.Persian],
    RequestCultureProviders = []
});
app.UseResponseCompression();
app.UseCors();
app.UseMiddleware<NovinERP.Server.Security.MaintenanceMiddleware>();
app.UseAuthentication();
app.UseRateLimiter(); // پس از احراز هویت تا محدودیت‌ها به تفکیک کاربر اعمال شوند
app.UseMiddleware<UserContextMiddleware>();
app.UseAuthorization();
app.UseMiddleware<NovinERP.Server.Security.IdempotencyMiddleware>();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapOpenApi("/openapi/{documentName}.json");
app.MapScalarApiReference("/api-docs", o => o.WithTitle("NovinERP API").WithTheme(ScalarTheme.BluePlanet));
app.MapHealthChecks("/health");
app.MapHub<LiveHubEndpoint>(LiveHub.Path);

var api = app.MapGroup("/api/v1");
api.MapAuthEndpoints();
api.MapPlatformEndpoints();
api.MapProductionEndpoints();
api.MapPlanningEndpoints();
api.MapInventoryEndpoints();
api.MapQualityMaintenanceEndpoints();
api.MapIIoTEndpoints();
api.MapDataEndpoints();
api.MapFinanceEndpoints();
api.MapLabelEndpoints();

app.MapAccountEndpoints();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.Run();

public partial class Program;
