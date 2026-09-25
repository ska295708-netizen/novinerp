using System.Globalization;
using System.Text.Json;
using NovinERP.Domain.Common;
using NovinERP.Domain.IIoT;

namespace NovinERP.IIoT.Connectors;

/// <summary>یک مقدار خوانده‌شده از تجهیز (مقدار مهندسی، پس از اعمال مقیاس).</summary>
public readonly record struct TagReading(Guid TagId, double? Value, string? Text, DateTime Timestamp, bool Good);

/// <summary>
/// قرارداد مشترک همه درایورهای صنعتی. درایورهای Poll-محور ReadAsync را پیاده می‌کنند و
/// درایورهای Push-محور (MQTT، سریال) با رویداد ValueReceived مقدار ارسال می‌کنند.
/// </summary>
public interface IDeviceConnector : IAsyncDisposable
{
    bool IsConnected { get; }
    bool SupportsPolling { get; }
    event Action<TagReading>? ValueReceived;
    Task ConnectAsync(CancellationToken ct);
    Task<IReadOnlyList<TagReading>> ReadAsync(IReadOnlyList<DeviceTag> tags, CancellationToken ct);
    Task<bool> WriteAsync(DeviceTag tag, double value, CancellationToken ct);
    Task<bool> WriteTextAsync(DeviceTag tag, string value, CancellationToken ct) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? WriteAsync(tag, d, ct) : Task.FromResult(false);
}

public abstract class ConnectorBase(Device device, IReadOnlyList<DeviceTag> tags) : IDeviceConnector
{
    protected Device Device { get; } = device;
    protected IReadOnlyList<DeviceTag> Tags { get; } = tags;
    protected Dictionary<string, string> Options { get; } = device.ParseOptions();

    public abstract bool IsConnected { get; }
    public virtual bool SupportsPolling => true;
    public event Action<TagReading>? ValueReceived;
    public abstract Task ConnectAsync(CancellationToken ct);
    public abstract Task<IReadOnlyList<TagReading>> ReadAsync(IReadOnlyList<DeviceTag> tags, CancellationToken ct);
    public abstract Task<bool> WriteAsync(DeviceTag tag, double value, CancellationToken ct);
    public virtual Task<bool> WriteTextAsync(DeviceTag tag, string value, CancellationToken ct) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? WriteAsync(tag, d, ct) : Task.FromResult(false);
    public virtual ValueTask DisposeAsync() => ValueTask.CompletedTask;

    protected void Publish(TagReading r) => ValueReceived?.Invoke(r);

    protected string Opt(string key, string fallback) => Options.TryGetValue(key, out var v) ? v : fallback;
    protected int OptInt(string key, int fallback) => Options.TryGetValue(key, out var v) && int.TryParse(v, out var i) ? i : fallback;
    protected double OptDouble(string key, double fallback) =>
        Options.TryGetValue(key, out var v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : fallback;

    protected static TagReading Good(DeviceTag tag, double raw) => new(tag.Id, tag.ApplyScaling(raw), null, DateTime.UtcNow, true);
    protected static TagReading Text(DeviceTag tag, string text) => new(tag.Id, double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? tag.ApplyScaling(d) : null, text, DateTime.UtcNow, true);
    protected static TagReading Bad(DeviceTag tag) => new(tag.Id, null, null, DateTime.UtcNow, false);

    /// <summary>استخراج مقدار از JSON با مسیر ساده مثل $.data.items[0].value</summary>
    public static string? JsonPath(string json, string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var el = doc.RootElement;
            foreach (var raw in path.TrimStart('$').Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                var part = raw;
                int? index = null;
                var bracket = part.IndexOf('[');
                if (bracket >= 0)
                {
                    index = int.Parse(part[(bracket + 1)..part.IndexOf(']')], CultureInfo.InvariantCulture);
                    part = part[..bracket];
                }
                if (part.Length > 0)
                {
                    if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(part, out el)) return null;
                }
                if (index.HasValue)
                {
                    if (el.ValueKind != JsonValueKind.Array || el.GetArrayLength() <= index) return null;
                    el = el[index.Value];
                }
            }
            return el.ValueKind switch
            {
                JsonValueKind.String => el.GetString(),
                JsonValueKind.True => "1",
                JsonValueKind.False => "0",
                JsonValueKind.Null => null,
                _ => el.GetRawText()
            };
        }
        catch (JsonException) { return null; }
    }

    public static double ToDouble(object? v) => v switch
    {
        null => double.NaN,
        bool b => b ? 1 : 0,
        IConvertible c => c.ToDouble(CultureInfo.InvariantCulture),
        _ => double.TryParse(v.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN
    };
}

public static class ConnectorFactory
{
    public static IDeviceConnector Create(Device device, IReadOnlyList<DeviceTag> tags, IHttpClientFactory http) => device.Protocol switch
    {
        DeviceProtocol.Simulator => new SimulatorConnector(device, tags),
        DeviceProtocol.ModbusTcp => new ModbusTcpConnector(device, tags),
        DeviceProtocol.ModbusRtu => new ModbusRtuConnector(device, tags),
        DeviceProtocol.OpcUa => new OpcUaConnector(device, tags),
        DeviceProtocol.Mqtt => new MqttConnector(device, tags),
        DeviceProtocol.SiemensS7 => new S7Connector(device, tags),
        DeviceProtocol.Http => new HttpConnector(device, tags, http.CreateClient("iiot")),
        DeviceProtocol.SerialAscii => new SerialAsciiConnector(device, tags),
        _ => throw new NotSupportedException($"پروتکل {device.Protocol} پشتیبانی نمی‌شود.")
    };
}
