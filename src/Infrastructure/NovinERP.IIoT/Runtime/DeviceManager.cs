using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Common;
using NovinERP.Application.Dashboard;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.IIoT;
using NovinERP.IIoT.Connectors;

namespace NovinERP.IIoT.Runtime;

public sealed class IIoTOptions
{
    public bool EnableCollection { get; set; } = true;
    public int MinSampleIntervalSeconds { get; set; } = 10;
    public int RetentionDays { get; set; } = 30;
    public int SensorReportIntervalSeconds { get; set; } = 60;
    public int TagDbUpdateSeconds { get; set; } = 5;
    public int BroadcastIntervalMs { get; set; } = 1000;
    public int ConfigRefreshSeconds { get; set; } = 30;
}

/// <summary>صف پرسرعت مقادیر ورودی از همه درایورها و ورود HTTP.</summary>
public sealed class TelemetryChannel
{
    private readonly Channel<TagReading> _channel = Channel.CreateBounded<TagReading>(new BoundedChannelOptions(200_000)
    {
        FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true
    });
    public ChannelReader<TagReading> Reader => _channel.Reader;
    public void Write(TagReading r) => _channel.Writer.TryWrite(r);
}

public sealed class LiveTagCache : ILiveTagCache
{
    private readonly ConcurrentDictionary<Guid, (double? Value, string? Text, DateTime Timestamp, bool Good)> _values = new();
    public (double? Value, string? Text, DateTime Timestamp, bool Good)? Get(Guid tagId) => _values.TryGetValue(tagId, out var v) ? v : null;
    public void Set(TagReading r) => _values[r.TagId] = (r.Value, r.Text, r.Timestamp, r.Good);
}

/// <summary>ورود داده از گیت‌وی‌های خارجی از طریق REST (Push).</summary>
public interface ITelemetryIngestion
{
    Task<int> IngestAsync(IEnumerable<(string DeviceCode, string Tag, double? Value, string? Text, DateTime? Timestamp)> values, CancellationToken ct = default);
}

/// <summary>
/// مدیر دستگاه‌ها: برای هر دستگاه فعال یک Worker مستقل با اتصال خودکار مجدد (Backoff نمایی)،
/// نمونه‌برداری دوره‌ای، دریافت رویدادهای Push، و بارگذاری مجدد پیکربندی در صورت تغییر.
/// </summary>
public sealed class DeviceManager(IServiceScopeFactory scopes, IHttpClientFactory http, TelemetryChannel channel,
    MaintenanceGate gate, IOptions<IIoTOptions> options, ILogger<DeviceManager> logger) : BackgroundService, IDeviceGateway, ITelemetryIngestion
{
    private sealed class Worker
    {
        public required Device Device;
        public required List<DeviceTag> Tags;
        public required CancellationTokenSource Cts;
        public IDeviceConnector? Connector;
        public Task? Task;
        public string Signature = "";
        public readonly SemaphoreSlim WriteLock = new(1, 1);
    }

    private readonly ConcurrentDictionary<Guid, Worker> _workers = new();
    // ثبت وضعیت همه دستگاه‌ها با چند اتصال محدود: بدون آن، شروع همزمان صدها دستگاه کل Connection Pool پایگاه داده را پر می‌کرد
    private readonly SemaphoreSlim _statusWrites = new(4, 4);
    private readonly ConcurrentDictionary<(string Device, string Tag), Guid> _tagIndex = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.EnableCollection) return;
        await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        var generation = gate.Generation;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var work = gate.TryBeginWork();
                if (work is not null)
                {
                    if (generation != gate.Generation)
                    {
                        // پس از بازیابی پشتیبان همه اتصال‌ها با پیکربندی جدید از نو ساخته می‌شوند
                        generation = gate.Generation;
                        foreach (var id in _workers.Keys.ToList()) await StopWorkerAsync(id);
                    }
                    await SyncAsync(stoppingToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Device sync failed"); }
            for (var s = 0; s < options.Value.ConfigRefreshSeconds; s++)
            {
                if (generation != gate.Generation && !gate.IsActive) break;
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
        }
    }

    private async Task SyncAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var devices = await db.Devices.AsNoTracking().Include(d => d.Tags).ToListAsync(ct);

        _tagIndex.Clear();
        foreach (var d in devices)
            foreach (var t in d.Tags)
                _tagIndex[(d.Code.ToUpperInvariant(), t.Name.ToUpperInvariant())] = t.Id;

        var enabled = devices.Where(d => d.IsEnabled).ToDictionary(d => d.Id);
        foreach (var (id, w) in _workers)
        {
            if (!enabled.TryGetValue(id, out var d) || Signature(d) != w.Signature)
            {
                await StopWorkerAsync(id);
            }
        }
        foreach (var d in enabled.Values.Where(d => !_workers.ContainsKey(d.Id)))
            StartWorker(d);
    }

    private static string Signature(Device d) =>
        $"{d.Protocol}|{d.Endpoint}|{d.Options}|{d.PollingIntervalMs}|{string.Join(",", d.Tags.OrderBy(t => t.Id).Select(t => $"{t.Id}:{t.Address}:{t.DataType}:{t.Scale}:{t.Offset}"))}";

    private void StartWorker(Device d)
    {
        var w = new Worker { Device = d, Tags = d.Tags.ToList(), Cts = new CancellationTokenSource(), Signature = Signature(d) };
        _workers[d.Id] = w;
        w.Task = Task.Run(() => RunWorkerAsync(w, w.Cts.Token));
        logger.LogInformation("Device worker started: {Device} ({Protocol} {Endpoint})", d.Name, d.Protocol, d.Endpoint);
    }

    private async Task StopWorkerAsync(Guid id)
    {
        if (!_workers.TryRemove(id, out var w)) return;
        await w.Cts.CancelAsync();
        try { if (w.Task is not null) await w.Task.WaitAsync(TimeSpan.FromSeconds(5)); } catch (Exception) { /* ignore */ }
        if (w.Connector is not null) await w.Connector.DisposeAsync();
    }

    private async Task RunWorkerAsync(Worker w, CancellationToken ct)
    {
        var backoff = TimeSpan.FromSeconds(2);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await SetStatusAsync(w.Device.Id, DeviceStatus.Connecting, null, ct);
                w.Connector = ConnectorFactory.Create(w.Device, w.Tags, http);
                w.Connector.ValueReceived += channel.Write;
                await w.Connector.ConnectAsync(ct);
                await SetStatusAsync(w.Device.Id, DeviceStatus.Connected, null, ct);
                backoff = TimeSpan.FromSeconds(2);

                var interval = TimeSpan.FromMilliseconds(Math.Max(100, w.Device.PollingIntervalMs));
                var lastSeenUpdate = DateTime.MinValue;
                while (!ct.IsCancellationRequested && w.Connector.IsConnected)
                {
                    var sw = Stopwatch.StartNew();
                    if (w.Connector.SupportsPolling)
                    {
                        var readings = await w.Connector.ReadAsync(w.Tags, ct);
                        foreach (var r in readings) channel.Write(r);
                    }
                    if (DateTime.UtcNow - lastSeenUpdate > TimeSpan.FromSeconds(30))
                    {
                        await SetStatusAsync(w.Device.Id, DeviceStatus.Connected, null, ct);
                        lastSeenUpdate = DateTime.UtcNow;
                    }
                    var delay = interval - sw.Elapsed;
                    if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
                }
                if (!ct.IsCancellationRequested) throw new IOException("اتصال قطع شد");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning("Device {Device} error: {Message}. Retrying in {Delay}s", w.Device.Name, ex.Message, backoff.TotalSeconds);
                foreach (var t in w.Tags) channel.Write(new TagReading(t.Id, null, null, DateTime.UtcNow, false));
                await SetStatusAsync(w.Device.Id, DeviceStatus.Faulted, ex.Message, CancellationToken.None);
                if (w.Connector is not null)
                {
                    w.Connector.ValueReceived -= channel.Write;
                    try { await w.Connector.DisposeAsync(); } catch (Exception) { /* ignore */ }
                    w.Connector = null;
                }
                try { await Task.Delay(backoff, ct); } catch (OperationCanceledException) { break; }
                backoff = TimeSpan.FromSeconds(Math.Min(60, backoff.TotalSeconds * 2));
            }
        }
        await SetStatusAsync(w.Device.Id, DeviceStatus.Disconnected, null, CancellationToken.None);
    }

    private async Task SetStatusAsync(Guid deviceId, DeviceStatus status, string? error, CancellationToken ct)
    {
        var entered = false;
        try
        {
            using var work = gate.TryBeginWork();
            if (work is null) return;
            await _statusWrites.WaitAsync(ct);
            entered = true;
            using var scope = scopes.CreateScope();
            scope.ServiceProvider.GetService<ISystemIdentityScope>()?.SetSystem("iiot");
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var d = await db.Devices.Include(x => x.Machine).FirstOrDefaultAsync(x => x.Id == deviceId, ct);
            if (d is null) return;
            var changed = d.Status != status;
            d.Status = status;
            d.LastSeenAt = status == DeviceStatus.Connected ? DateTime.UtcNow : d.LastSeenAt;
            d.LastError = error is null ? null : error.Length > 480 ? error[..480] : error;
            db.AuditEnabled = false;
            await db.SaveChangesAsync(ct);
            if (changed)
            {
                var live = scope.ServiceProvider.GetRequiredService<ILiveNotifier>();
                await live.DeviceStatusAsync(new DeviceStatusDto(d.Id, d.Code, d.Name, d.Protocol.Title(), d.Endpoint, d.Status.Title(),
                    d.LastSeenAt, d.LastError, 0, d.Machine?.Name, d.AllowRemoteControl));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Could not update device status");
        }
        finally
        {
            if (entered) _statusWrites.Release();
        }
    }

    // ------------------------------------------------------------------ IDeviceGateway
    public bool IsConnected(Guid deviceId) => _workers.TryGetValue(deviceId, out var w) && w.Connector?.IsConnected == true;

    public async Task<bool> WriteTagAsync(Guid deviceId, Guid tagId, double value, CancellationToken ct = default)
    {
        if (!_workers.TryGetValue(deviceId, out var w) || w.Connector is not { IsConnected: true } c)
            throw new BusinessException("دستگاه متصل نیست.");
        var tag = w.Tags.FirstOrDefault(t => t.Id == tagId) ?? throw new NotFoundException("تگ", tagId);
        await w.WriteLock.WaitAsync(ct);
        try { return await c.WriteAsync(tag, value, ct); }
        finally { w.WriteLock.Release(); }
    }

    public async Task<bool> WriteTagAsync(Guid deviceId, Guid tagId, string value, CancellationToken ct = default)
    {
        if (!_workers.TryGetValue(deviceId, out var w) || w.Connector is not { IsConnected: true } c)
            throw new BusinessException("دستگاه متصل نیست.");
        var tag = w.Tags.FirstOrDefault(t => t.Id == tagId) ?? throw new NotFoundException("تگ", tagId);
        await w.WriteLock.WaitAsync(ct);
        try { return await c.WriteTextAsync(tag, value, ct); }
        finally { w.WriteLock.Release(); }
    }

    public async Task<DeviceTestResult> TestAsync(Guid deviceId, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var device = await db.Devices.AsNoTracking().Include(d => d.Tags).FirstOrDefaultAsync(d => d.Id == deviceId, ct)
                     ?? throw new NotFoundException("دستگاه", deviceId);
        var sw = Stopwatch.StartNew();
        await using var connector = ConnectorFactory.Create(device, device.Tags, http);
        var received = new ConcurrentBag<TagReading>();
        connector.ValueReceived += received.Add;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await connector.ConnectAsync(timeout.Token);
            IReadOnlyList<TagReading> values = connector.SupportsPolling ? await connector.ReadAsync(device.Tags, timeout.Token) : [];
            if (!connector.SupportsPolling) await Task.Delay(TimeSpan.FromSeconds(3), timeout.Token);
            var all = values.Concat(received).ToList();
            var dto = device.Tags.Select(t =>
            {
                var r = all.LastOrDefault(x => x.TagId == t.Id);
                return new TagValueDto(t.Id, t.Name, t.DisplayName, r.TagId == Guid.Empty ? null : r.Value, r.Text, t.Unit,
                    r.TagId == Guid.Empty ? null : r.Timestamp, r.Good, t.Purpose.ToString());
            }).ToList();
            return new DeviceTestResult(true, $"اتصال موفق — {all.Count(v => v.Good)} مقدار معتبر دریافت شد.", sw.ElapsedMilliseconds, dto);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new DeviceTestResult(false, "خطا در اتصال: " + ex.Message, sw.ElapsedMilliseconds, []);
        }
    }

    public async Task RestartDeviceAsync(Guid deviceId, CancellationToken ct = default)
    {
        await StopWorkerAsync(deviceId);
        await SyncAsync(ct);
    }

    // ------------------------------------------------------------------ Ingestion
    public Task<int> IngestAsync(IEnumerable<(string DeviceCode, string Tag, double? Value, string? Text, DateTime? Timestamp)> values, CancellationToken ct = default)
    {
        var count = 0;
        foreach (var v in values)
        {
            if (!_tagIndex.TryGetValue((v.DeviceCode.ToUpperInvariant(), v.Tag.ToUpperInvariant()), out var tagId)) continue;
            channel.Write(new TagReading(tagId, v.Value, v.Text, v.Timestamp?.ToUniversalTime() ?? DateTime.UtcNow, true));
            count++;
        }
        return Task.FromResult(count);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (var id in _workers.Keys.ToList()) await StopWorkerAsync(id);
        await base.StopAsync(cancellationToken);
    }
}
