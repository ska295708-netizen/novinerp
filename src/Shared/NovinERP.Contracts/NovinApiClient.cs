using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace NovinERP.Contracts;

/// <summary>
/// کلاینت رسمی API نوین ERP برای دسکتاپ، سرویس‌های یکپارچه‌سازی و ابزارهای خط فرمان.
/// شامل احراز هویت JWT، تمدید خودکار توکن و اتصال بلادرنگ SignalR.
/// </summary>
public sealed class NovinApiClient : IDisposable
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        ReferenceHandler = ReferenceHandler.IgnoreCycles,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _http;
    private string? _refreshToken;
    private HubConnection? _hub;

    public NovinApiClient(string baseUrl, HttpMessageHandler? handler = null)
    {
        BaseUrl = baseUrl.TrimEnd('/');
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.BaseAddress = new Uri(BaseUrl + "/");
        _http.Timeout = TimeSpan.FromSeconds(60);
        _http.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue("fa-IR"));
    }

    public string BaseUrl { get; }
    public string? AccessToken { get; private set; }
    public DateTime TokenExpiresAt { get; private set; }
    public UserInfoDto? CurrentUser { get; private set; }
    public bool IsAuthenticated => AccessToken is not null;
    public HubConnection? Hub => _hub;

    public event Action? SessionExpired;

    public bool Can(string permission) => CurrentUser is not null && Permissions.Has(CurrentUser.Permissions, permission);

    // ---------------------------------------------------------------- Auth
    public async Task<LoginResponse> LoginAsync(string userName, string password, string? twoFactorCode = null, CancellationToken ct = default)
    {
        var res = await _http.PostAsJsonAsync("api/v1/auth/login", new LoginRequest(userName, password, Environment.MachineName, twoFactorCode), JsonOptions, ct);
        if (res.StatusCode == HttpStatusCode.Unauthorized)
        {
            var body = await res.Content.ReadAsStringAsync(ct);
            if (body.Contains("requiresTwoFactor", StringComparison.Ordinal))
                throw new TwoFactorRequiredException(string.IsNullOrWhiteSpace(twoFactorCode) ? "کد تأیید دومرحله‌ای را وارد کنید." : "کد تأیید دومرحله‌ای نادرست است.");
            throw new ApiException(401, "نام کاربری یا رمز عبور نادرست است.");
        }
        var login = await ReadAsync<LoginResponse>(res, ct);
        ApplyLogin(login);
        return login;
    }

    public void UseApiKey(string apiKey) => _http.DefaultRequestHeaders.Add("X-Api-Key", apiKey);

    private void ApplyLogin(LoginResponse login)
    {
        AccessToken = login.AccessToken;
        TokenExpiresAt = login.ExpiresAt;
        _refreshToken = login.RefreshToken;
        CurrentUser = login.User;
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", AccessToken);
    }

    private async Task<bool> TryRefreshAsync(CancellationToken ct)
    {
        if (_refreshToken is null) return false;
        using var req = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/refresh")
        {
            Content = JsonContent.Create(new RefreshRequest(_refreshToken), options: JsonOptions)
        };
        var res = await _http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode) return false;
        ApplyLogin(await ReadAsync<LoginResponse>(res, ct));
        return true;
    }

    public void Logout()
    {
        AccessToken = null;
        _refreshToken = null;
        CurrentUser = null;
        _http.DefaultRequestHeaders.Authorization = null;
    }

    // ---------------------------------------------------------------- Generic HTTP
    public async Task<T> GetAsync<T>(string url, CancellationToken ct = default)
    {
        var res = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, url), ct);
        return await ReadAsync<T>(res, ct);
    }

    public async Task<T> PostAsync<T>(string url, object? body, CancellationToken ct = default)
    {
        var res = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = body is null ? null : JsonContent.Create(body, body.GetType(), options: JsonOptions)
        }, ct);
        return await ReadAsync<T>(res, ct);
    }

    public async Task PostAsync(string url, object? body, CancellationToken ct = default)
    {
        var res = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = body is null ? null : JsonContent.Create(body, body.GetType(), options: JsonOptions)
        }, ct);
        await EnsureSuccessAsync(res, ct);
    }

    public async Task<T> PutAsync<T>(string url, object body, CancellationToken ct = default)
    {
        var res = await SendAsync(() => new HttpRequestMessage(HttpMethod.Put, url)
        {
            Content = JsonContent.Create(body, body.GetType(), options: JsonOptions)
        }, ct);
        return await ReadAsync<T>(res, ct);
    }

    public async Task DeleteAsync(string url, CancellationToken ct = default)
    {
        var res = await SendAsync(() => new HttpRequestMessage(HttpMethod.Delete, url), ct);
        await EnsureSuccessAsync(res, ct);
    }

    public async Task<byte[]> DownloadAsync(string url, CancellationToken ct = default)
    {
        var res = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, url), ct);
        await EnsureSuccessAsync(res, ct);
        return await res.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task<byte[]> DownloadPostAsync(string url, object body, CancellationToken ct = default)
    {
        var res = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(body, body.GetType(), options: JsonOptions)
        }, ct);
        await EnsureSuccessAsync(res, ct);
        return await res.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task<ImportResultDto> UploadAsync(string url, Stream file, string fileName, CancellationToken ct = default)
    {
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        var bytes = ms.ToArray();
        var res = await SendAsync(() =>
        {
            var content = new MultipartFormDataContent();
            content.Add(new ByteArrayContent(bytes), "file", fileName);
            return new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        }, ct);
        return await ReadAsync<ImportResultDto>(res, ct);
    }

    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> factory, CancellationToken ct)
    {
        if (AccessToken is not null && TokenExpiresAt < DateTime.UtcNow.AddMinutes(1))
            await TryRefreshAsync(ct);

        var res = await _http.SendAsync(factory(), ct);
        if (res.StatusCode == HttpStatusCode.Unauthorized && await TryRefreshAsync(ct))
            res = await _http.SendAsync(factory(), ct);
        if (res.StatusCode == HttpStatusCode.Unauthorized)
            SessionExpired?.Invoke();
        return res;
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage res, CancellationToken ct)
    {
        await EnsureSuccessAsync(res, ct);
        return (await res.Content.ReadFromJsonAsync<T>(JsonOptions, ct))!;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage res, CancellationToken ct)
    {
        if (res.IsSuccessStatusCode) return;
        var body = await res.Content.ReadAsStringAsync(ct);
        string message = res.StatusCode switch
        {
            HttpStatusCode.Forbidden => "شما مجوز انجام این عملیات را ندارید.",
            HttpStatusCode.NotFound => "مورد درخواستی یافت نشد.",
            _ => $"خطای سرور ({(int)res.StatusCode})"
        };
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String) message = d.GetString()!;
            else if (doc.RootElement.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String) message = t.GetString()!;
            else if (doc.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String) message = m.GetString()!;
        }
        catch (JsonException) { /* بدنه JSON نیست */ }
        throw new ApiException((int)res.StatusCode, message);
    }

    // ---------------------------------------------------------------- Endpoints
    public Task<DashboardDto> GetDashboardAsync(CancellationToken ct = default) => GetAsync<DashboardDto>("api/v1/dashboard", ct);
    public Task<List<MachineStatusDto>> GetMachinesAsync(CancellationToken ct = default) => GetAsync<List<MachineStatusDto>>("api/v1/machines/status", ct);

    public Task<PagedResult<WorkOrderDto>> GetWorkOrdersAsync(string? status = null, string? search = null, int page = 1, int pageSize = 50, CancellationToken ct = default)
        => GetAsync<PagedResult<WorkOrderDto>>($"api/v1/work-orders?status={Uri.EscapeDataString(status ?? "")}&search={Uri.EscapeDataString(search ?? "")}&page={page}&pageSize={pageSize}", ct);

    public Task<WorkOrderDetailDto> GetWorkOrderAsync(Guid id, CancellationToken ct = default) => GetAsync<WorkOrderDetailDto>($"api/v1/work-orders/{id}", ct);
    public Task<OperationResult> CreateWorkOrderAsync(CreateWorkOrderRequest r, CancellationToken ct = default) => PostAsync<OperationResult>("api/v1/work-orders", r, ct);
    public Task<OperationResult> ChangeWorkOrderStatusAsync(Guid id, string action, CancellationToken ct = default) => PostAsync<OperationResult>($"api/v1/work-orders/{id}/{action}", null, ct);
    public Task<OperationResult> ReportProductionAsync(ProductionReportRequest r, CancellationToken ct = default) => PostAsync<OperationResult>("api/v1/production/report", r, ct);
    public Task<OperationResult> OperationActionAsync(OperationActionRequest r, CancellationToken ct = default) => PostAsync<OperationResult>("api/v1/production/operation-action", r, ct);
    public Task<OperationResult> ReportDowntimeAsync(DowntimeRequest r, CancellationToken ct = default) => PostAsync<OperationResult>("api/v1/production/downtime", r, ct);

    public Task<MrpRunResultDto> RunMrpAsync(MrpRunRequest r, CancellationToken ct = default) => PostAsync<MrpRunResultDto>("api/v1/planning/mrp", r, ct);
    public Task<ScheduleResultDto> ScheduleAsync(ScheduleRequest r, CancellationToken ct = default) => PostAsync<ScheduleResultDto>("api/v1/planning/schedule", r, ct);

    public Task<List<StockBalanceDto>> GetStockAsync(string? search = null, CancellationToken ct = default) => GetAsync<List<StockBalanceDto>>($"api/v1/inventory/stock?search={Uri.EscapeDataString(search ?? "")}", ct);
    public Task<ItemScanDto> ScanAsync(string code, CancellationToken ct = default) => GetAsync<ItemScanDto>($"api/v1/inventory/scan/{Uri.EscapeDataString(code)}", ct);
    public Task<OperationResult> PostInventoryAsync(InventoryPostRequest r, CancellationToken ct = default) => PostAsync<OperationResult>("api/v1/inventory/transactions", r, ct);

    public Task<List<AlarmDto>> GetAlarmsAsync(bool activeOnly = true, CancellationToken ct = default) => GetAsync<List<AlarmDto>>($"api/v1/iiot/alarms?activeOnly={activeOnly}", ct);
    public Task AcknowledgeAlarmAsync(Guid id, string? comment = null, CancellationToken ct = default) => PostAsync($"api/v1/iiot/alarms/{id}/ack", new { comment }, ct);
    public Task<List<DeviceStatusDto>> GetDevicesAsync(CancellationToken ct = default) => GetAsync<List<DeviceStatusDto>>("api/v1/iiot/devices", ct);
    public Task<List<TagHistoryPointDto>> GetTagHistoryAsync(Guid tagId, DateTime from, DateTime to, CancellationToken ct = default)
        => GetAsync<List<TagHistoryPointDto>>($"api/v1/iiot/tags/{tagId}/history?from={from:O}&to={to:O}", ct);

    public Task<List<RemoteCommandDto>> GetRemoteCommandsAsync(Guid? machineId = null, CancellationToken ct = default) => GetAsync<List<RemoteCommandDto>>(machineId.HasValue ? $"api/v1/remote/commands?machineId={machineId}" : "api/v1/remote/commands", ct);
    public Task<CommandExecutionDto> ExecuteCommandAsync(ExecuteCommandRequest r, CancellationToken ct = default) => PostAsync<CommandExecutionDto>("api/v1/remote/execute", r, ct);
    public Task<List<CommandExecutionDto>> GetCommandLogAsync(CancellationToken ct = default) => GetAsync<List<CommandExecutionDto>>("api/v1/remote/executions", ct);
    public Task<CommandExecutionDto> ApproveCommandAsync(Guid executionId, bool approve, CancellationToken ct = default) => PostAsync<CommandExecutionDto>($"api/v1/remote/executions/{executionId}/{(approve ? "approve" : "reject")}", null, ct);

    public Task<List<ReportDefinitionDto>> GetReportsAsync(CancellationToken ct = default) => GetAsync<List<ReportDefinitionDto>>("api/v1/reports", ct);
    public Task<ReportResultDto> RunReportAsync(ReportRunRequest r, CancellationToken ct = default) => PostAsync<ReportResultDto>("api/v1/reports/run", r, ct);
    public Task<byte[]> ExportReportAsync(ReportRunRequest r, string format, CancellationToken ct = default) => DownloadPostAsync($"api/v1/reports/export?format={format}", r, ct);

    public Task<List<EntityMetadataDto>> GetMetadataAsync(CancellationToken ct = default) => GetAsync<List<EntityMetadataDto>>("api/v1/data/metadata", ct);
    public Task<PagedResult<JsonElement>> QueryEntityAsync(string route, QueryRequest q, CancellationToken ct = default)
        => GetAsync<PagedResult<JsonElement>>($"api/v1/data/{route}?page={q.Page}&pageSize={q.PageSize}&search={Uri.EscapeDataString(q.Search ?? "")}&sortBy={q.SortBy}&descending={q.Descending}&filter={Uri.EscapeDataString(q.Filter ?? "")}", ct);
    public Task<List<LookupItem>> LookupAsync(string route, string? search = null, CancellationToken ct = default)
        => GetAsync<List<LookupItem>>($"api/v1/data/{route}/lookup?search={Uri.EscapeDataString(search ?? "")}", ct);
    public Task<byte[]> ExportEntityAsync(string route, string format, CancellationToken ct = default) => DownloadAsync($"api/v1/data/{route}/export?format={format}", ct);
    public Task<ImportResultDto> ImportEntityAsync(string route, Stream file, string fileName, CancellationToken ct = default) => UploadAsync($"api/v1/data/{route}/import", file, fileName, ct);

    public Task<List<NotificationDto>> GetNotificationsAsync(CancellationToken ct = default) => GetAsync<List<NotificationDto>>("api/v1/notifications", ct);
    public Task<List<SearchResultDto>> SearchAsync(string q, CancellationToken ct = default) => GetAsync<List<SearchResultDto>>($"api/v1/search?q={Uri.EscapeDataString(q)}", ct);

    // ---------------------------------------------------------------- Real-time
    public async Task<HubConnection> ConnectLiveAsync(CancellationToken ct = default)
    {
        if (_hub is not null) return _hub;
        _hub = new HubConnectionBuilder()
            .WithUrl(BaseUrl + LiveHub.Path, o => o.AccessTokenProvider = () => Task.FromResult(AccessToken))
            .WithAutomaticReconnect([TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)])
            .AddJsonProtocol(o =>
            {
                o.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
            })
            .Build();
        await _hub.StartAsync(ct);
        return _hub;
    }

    public void Dispose()
    {
        _hub?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _http.Dispose();
    }
}

public class ApiException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

/// <summary>کاربر ورود دومرحله‌ای دارد و باید کد برنامه احراز هویت را وارد کند.</summary>
public sealed class TwoFactorRequiredException(string message) : ApiException(401, message);
