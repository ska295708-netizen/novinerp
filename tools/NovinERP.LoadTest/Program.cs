using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.SignalR.Client;

// آزمون بار نوین ERP: ورود همزمان (شروع شیفت)، دستگاه‌های شبیه‌سازی‌شده، کاربران همزمان API،
// گیت‌وی‌های ارسال داده (ingest) و کلاینت‌های زنده SignalR. فقط روی محیط آزمایشی اجرا شود.
//
// dotnet run --project tools/NovinERP.LoadTest -- --url http://localhost:5080 --devices 100 --users 50 --gateways 20 --signalr 30 --duration 120

var opt = Options.Parse(args);
if (opt is null) return 1;
using var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = 512, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
{
    BaseAddress = new Uri(opt.Url.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(60)
};
var stats = new Stats();
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
CancellationTokenSource? stop = null;

Console.WriteLine($"Target {opt.Url} | devices {opt.Devices} | users {opt.Users} | gateways {opt.Gateways} | signalr {opt.SignalR} | duration {opt.Duration}s");
var admin = await LoginAsync(opt.User, opt.Password) ?? throw new InvalidOperationException("admin login failed");

// ------------------------------------------------------------------ ۱. ورود همزمان (شروع شیفت)
if (opt.Logins > 0)
{
    var demo = new[] { ("manager", "Manager@123"), ("planner", "Planner@123"), ("supervisor", "Supervisor@123"), ("operator", "Operator@123"),
        ("quality", "Quality@123"), ("maint", "Maint@123"), ("store", "Store@123"), ("account", "Account@123") };
    // هر ترمینال IP جداگانه دارد (از طریق X-Forwarded-For؛ سرور آن را فقط از پراکسی‌های مورد اعتماد مانند localhost می‌پذیرد)
    await Task.WhenAll(Enumerable.Range(0, opt.Logins).Select(i =>
        LoginAsync(demo[i % demo.Length].Item1, demo[i % demo.Length].Item2, "login burst", $"10.20.{i / 250}.{i % 250 + 1}")));
    stats.Print("Login burst");
    stats.Reset();
}

// ------------------------------------------------------------------ ۲. آماده‌سازی
var prefix = "LOAD-" + DateTime.UtcNow.ToString("HHmmss", CultureInfo.InvariantCulture);
var created = new List<string>();
for (var i = 0; i < opt.Devices; i++)
{
    var dev = await PostDataAsync("devices", new
    {
        code = $"{prefix}-D{i:000}", name = $"دستگاه آزمون بار {i}", protocol = "Simulator", endpoint = $"sim://load{i}",
        options = "cycle=5;scrapRate=0.02;downChance=0.001", pollingIntervalMs = 1000, isEnabled = true
    });
    created.Add(dev);
    foreach (var (name, purpose, deadband) in new[] { ("GoodCount", "GoodCounter", 0.0), ("ScrapCount", "ScrapCounter", 0.0), ("Running", "RunningState", 0.0),
                 ("FaultCode", "FaultCode", 0.0), ("Temperature", "Temperature", 0.2), ("Pressure", "Pressure", 0.5), ("Vibration", "Vibration", 0.05), ("Power", "Power", 0.1) })
        await PostDataAsync("tags", new { deviceId = dev, name, address = name, dataType = "Float32", purpose, deadband, historize = true });
}
string? apiKey = null;
var gatewayCodes = new List<string>();
if (opt.Gateways > 0)
{
    var key = await http.SendAsync(Auth(HttpMethod.Post, "api/v1/admin/api-keys", admin,
        new { name = prefix + " gateways", permissions = new[] { "IIoT.Configure" }, expiresAt = DateTime.UtcNow.AddDays(1) }));
    apiKey = (await key.Content.ReadFromJsonAsync<JsonObject>())!["key"]!.GetValue<string>();
    for (var g = 0; g < opt.Gateways; g++)
    {
        var code = $"{prefix}-GW{g:00}";
        var dev = await PostDataAsync("devices", new { code, name = "گیت‌وی آزمون " + g, protocol = "Http", endpoint = "http://push.invalid", isEnabled = false });
        created.Add(dev);
        for (var t = 0; t < 20; t++)
            await PostDataAsync("tags", new { deviceId = dev, name = $"s{t}", address = $"s{t}", dataType = "Float32", purpose = "General", deadband = 0.5, historize = true });
        gatewayCodes.Add(code);
    }
    await Task.Delay(TimeSpan.FromSeconds(35)); // نمایه تگ‌ها در مدیر دستگاه (ConfigRefreshSeconds) به‌روز شود
}
stats.Print("Setup");
stats.Reset();

// ------------------------------------------------------------------ ۳. اجرای بار
stop = new CancellationTokenSource(TimeSpan.FromSeconds(opt.Duration));
var token = stop.Token;
long telemetryMessages = 0;
var hubs = new List<HubConnection>();
for (var s = 0; s < opt.SignalR; s++)
{
    var hub = new HubConnectionBuilder().WithUrl(opt.Url.TrimEnd('/') + "/hubs/live", o => o.AccessTokenProvider = () => Task.FromResult<string?>(admin)).Build();
    hub.On<JsonElement>("telemetry", _ => Interlocked.Increment(ref telemetryMessages));
    try
    {
        await hub.StartAsync();
        await hub.InvokeAsync("SubscribeAllTelemetry");
        hubs.Add(hub);
    }
    catch (Exception ex) { stats.Add("signalr connect", 0, false, ex.GetType().Name); }
}

var readPaths = new[]
{
    "api/v1/dashboard", "api/v1/machines/status", "api/v1/work-orders?pageSize=20", "api/v1/iiot/alarms", "api/v1/iiot/devices",
    "api/v1/inventory/stock", "api/v1/notifications", "api/v1/oee/trend?days=7", "api/v1/data/items?pageSize=25",
    "api/v1/maintenance/orders?openOnly=true", "api/v1/finance/summary", "api/v1/search?q=%D9%BE%D9%86%DA%A9%D9%87"
};
var sw = Stopwatch.StartNew();
var workers = new List<Task>();
for (var u = 0; u < opt.Users; u++)
{
    var seed = u;
    workers.Add(Task.Run(async () =>
    {
        var rnd = new Random(seed);
        while (!token.IsCancellationRequested)
        {
            var path = readPaths[rnd.Next(readPaths.Length)];
            await TimedAsync(Normalize(path), () => http.SendAsync(Auth(HttpMethod.Get, path, admin), token));
            try { await Task.Delay(rnd.Next(200, 1200), token); } catch (OperationCanceledException) { }
        }
    }));
}
foreach (var code in gatewayCodes)
{
    workers.Add(Task.Run(async () =>
    {
        var rnd = new Random(code.GetHashCode());
        while (!token.IsCancellationRequested)
        {
            var body = new { device = code, values = Enumerable.Range(0, 20).Select(t => new { tag = $"s{t}", value = Math.Round(50 + rnd.NextDouble() * 10, 2) }) };
            await TimedAsync("POST iiot/ingest", () =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, "api/v1/iiot/ingest") { Content = JsonContent.Create(body) };
                req.Headers.Add("X-Api-Key", apiKey);
                return http.SendAsync(req, token);
            });
            try { await Task.Delay(1000, token); } catch (OperationCanceledException) { }
        }
    }));
}
await Task.WhenAll(workers);
var elapsed = sw.Elapsed.TotalSeconds;
foreach (var h in hubs) await h.DisposeAsync();
stats.Print($"Load ({elapsed:0}s)");
Console.WriteLine($"Total requests/s: {stats.Total / elapsed:0.0} | SignalR clients: {hubs.Count}/{opt.SignalR} | telemetry batches received: {telemetryMessages} ({(hubs.Count == 0 ? 0 : telemetryMessages / elapsed / hubs.Count):0.0}/s per client)");

// ------------------------------------------------------------------ ۴. پاک‌سازی
if (opt.Cleanup)
{
    foreach (var id in created) await http.SendAsync(Auth(HttpMethod.Delete, $"api/v1/data/devices/{id}", admin));
    Console.WriteLine($"Removed {created.Count} test devices.");
}
return stats.Errors > 0 ? 2 : 0;

// ------------------------------------------------------------------ توابع کمکی
async Task<string?> LoginAsync(string user, string password, string label = "login", string? clientIp = null)
{
    string? token = null;
    await TimedAsync(label, async () =>
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/login") { Content = JsonContent.Create(new { userName = user, password }) };
        if (clientIp is not null) req.Headers.Add("X-Forwarded-For", clientIp);
        var res = await http.SendAsync(req);
        if (res.IsSuccessStatusCode) token = (await res.Content.ReadFromJsonAsync<JsonObject>())!["accessToken"]!.GetValue<string>();
        return res;
    });
    return token;
}

async Task<string> PostDataAsync(string route, object body)
{
    string? id = null;
    await TimedAsync("POST data/" + route, async () =>
    {
        var res = await http.SendAsync(Auth(HttpMethod.Post, "api/v1/data/" + route, admin, body));
        if (res.IsSuccessStatusCode) id = (await res.Content.ReadFromJsonAsync<JsonObject>(json))!["id"]!.ToString();
        else Console.WriteLine($"  {route}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        return res;
    });
    return id ?? throw new InvalidOperationException("Setup failed: " + route);
}

HttpRequestMessage Auth(HttpMethod method, string path, string? token, object? body = null)
{
    var req = new HttpRequestMessage(method, path);
    if (token is not null) req.Headers.Authorization = new("Bearer", token);
    if (body is not null) req.Content = JsonContent.Create(body);
    return req;
}

async Task TimedAsync(string name, Func<Task<HttpResponseMessage>> call)
{
    var t = Stopwatch.StartNew();
    try
    {
        using var res = await call();
        await res.Content.LoadIntoBufferAsync();
        stats.Add(name, t.Elapsed.TotalMilliseconds, res.IsSuccessStatusCode, ((int)res.StatusCode).ToString(CultureInfo.InvariantCulture));
    }
    catch (OperationCanceledException) when (stop is { IsCancellationRequested: true }) { }
    catch (Exception ex)
    {
        stats.Add(name, t.Elapsed.TotalMilliseconds, false, ex.GetType().Name);
    }
}

static string Normalize(string path) => "GET " + path.Replace("api/v1/", "").Split('?')[0];

sealed class Stats
{
    private readonly ConcurrentDictionary<string, ConcurrentBag<(double Ms, bool Ok, string Code)>> _items = new();
    public long Total => _items.Values.Sum(b => b.Count);
    public long Errors => _items.Values.Sum(b => b.Count(x => !x.Ok));

    public void Add(string name, double ms, bool ok, string code) => _items.GetOrAdd(name, _ => []).Add((ms, ok, code));
    public void Reset() => _items.Clear();

    public void Print(string title)
    {
        Console.WriteLine();
        Console.WriteLine($"== {title}");
        Console.WriteLine($"{"endpoint",-32}{"count",8}{"errors",8}{"p50",9}{"p95",9}{"p99",9}{"max",9}  codes");
        foreach (var (name, bag) in _items.OrderBy(k => k.Key))
        {
            var ms = bag.Select(x => x.Ms).Order().ToArray();
            double P(double q) => ms.Length == 0 ? 0 : ms[Math.Min(ms.Length - 1, (int)Math.Ceiling(q * ms.Length) - 1)];
            var codes = string.Join(" ", bag.GroupBy(x => x.Code).OrderByDescending(g => g.Count()).Select(g => $"{g.Key}×{g.Count()}"));
            Console.WriteLine($"{name,-32}{bag.Count,8}{bag.Count(x => !x.Ok),8}{P(.5),9:0}{P(.95),9:0}{P(.99),9:0}{(ms.Length == 0 ? 0 : ms[^1]),9:0}  {codes}");
        }
    }
}

sealed record Options(string Url, string User, string Password, int Devices, int Users, int Gateways, int SignalR, int Logins, int Duration, bool Cleanup)
{
    public static Options? Parse(string[] args)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) continue;
            d[args[i][2..]] = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : "true";
        }
        if (d.ContainsKey("help"))
        {
            Console.WriteLine("--url --user --password --devices N --users N --gateways N --signalr N --logins N --duration SEC --cleanup");
            return null;
        }
        int I(string k, int def) => d.TryGetValue(k, out var v) ? int.Parse(v, CultureInfo.InvariantCulture) : def;
        return new Options(d.GetValueOrDefault("url", "http://localhost:5080"), d.GetValueOrDefault("user", "admin"), d.GetValueOrDefault("password", "Admin@123"),
            I("devices", 50), I("users", 30), I("gateways", 10), I("signalr", 20), I("logins", 40), I("duration", 60), d.ContainsKey("cleanup"));
    }
}
