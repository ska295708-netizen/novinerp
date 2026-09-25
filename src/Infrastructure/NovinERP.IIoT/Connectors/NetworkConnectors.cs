using System.Globalization;
using System.IO.Ports;
using System.Text;
using System.Text.RegularExpressions;
using MQTTnet;
using NovinERP.Domain.Common;
using NovinERP.Domain.IIoT;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Configuration;
using S7.Net;

namespace NovinERP.IIoT.Connectors;

/// <summary>
/// اتصال OPC UA (استاندارد صنعت ۴.۰) — خواندن گروهی NodeId ها و نوشتن مقادیر.
/// آدرس تگ: ns=2;s=Machine1.Counter یا ns=3;i=1001. تنظیمات: user=..;password=..;security=None|Sign
/// </summary>
public sealed class OpcUaConnector(Device device, IReadOnlyList<DeviceTag> tags) : ConnectorBase(device, tags)
{
    private ISession? _session;
    public override bool IsConnected => _session?.Connected == true;

    public override async Task ConnectAsync(CancellationToken ct)
    {
        var app = new ApplicationInstance
        {
            ApplicationName = "NovinERP",
            ApplicationType = ApplicationType.Client
        };
        var config = new ApplicationConfiguration
        {
            ApplicationName = "NovinERP",
            ApplicationUri = Utils.Format("urn:{0}:NovinERP", System.Net.Dns.GetHostName()),
            ApplicationType = ApplicationType.Client,
            SecurityConfiguration = new SecurityConfiguration
            {
                ApplicationCertificate = new CertificateIdentifier { StoreType = "Directory", StorePath = "data/pki/own", SubjectName = "CN=NovinERP" },
                TrustedPeerCertificates = new CertificateTrustList { StoreType = "Directory", StorePath = "data/pki/trusted" },
                TrustedIssuerCertificates = new CertificateTrustList { StoreType = "Directory", StorePath = "data/pki/issuer" },
                RejectedCertificateStore = new CertificateTrustList { StoreType = "Directory", StorePath = "data/pki/rejected" },
                AutoAcceptUntrustedCertificates = Opt("autoAccept", "true") == "true"
            },
            TransportQuotas = new TransportQuotas { OperationTimeout = 15000 },
            ClientConfiguration = new ClientConfiguration { DefaultSessionTimeout = 60000 }
        };
        await config.ValidateAsync(ApplicationType.Client, ct);
        if (config.SecurityConfiguration.AutoAcceptUntrustedCertificates)
            config.CertificateValidator.CertificateValidation += (_, e) => e.Accept = true;
        app.ApplicationConfiguration = config;

        var useSecurity = !Opt("security", "None").Equals("None", StringComparison.OrdinalIgnoreCase);
        var endpointDescription = await CoreClientUtils.SelectEndpointAsync(config, Device.Endpoint, useSecurity, 15000, ct: ct);
        var endpoint = new ConfiguredEndpoint(null, endpointDescription, EndpointConfiguration.Create(config));
        IUserIdentity identity = Options.TryGetValue("user", out var user)
            ? new UserIdentity(user, Encoding.UTF8.GetBytes(Opt("password", "")))
            : new UserIdentity(new AnonymousIdentityToken());
        _session = await new DefaultSessionFactory(null!).CreateAsync(config, endpoint, false, "NovinERP-" + Device.Code, 60000, identity, null, ct);
    }

    public override async Task<IReadOnlyList<TagReading>> ReadAsync(IReadOnlyList<DeviceTag> tags, CancellationToken ct)
    {
        if (_session is null) throw new InvalidOperationException("OPC UA session is not open");
        var nodes = new ReadValueIdCollection(tags.Select(t => new ReadValueId { NodeId = NodeId.Parse(t.Address), AttributeId = Attributes.Value }));
        var response = await _session.ReadAsync(null, 0, TimestampsToReturn.Source, nodes, ct);
        var results = new List<TagReading>(tags.Count);
        for (var i = 0; i < tags.Count; i++)
        {
            var dv = response.Results[i];
            if (!StatusCode.IsGood(dv.StatusCode)) { results.Add(Bad(tags[i])); continue; }
            if (dv.Value is string s) results.Add(Text(tags[i], s));
            else results.Add(Good(tags[i], ToDouble(dv.Value)));
        }
        return results;
    }

    public override async Task<bool> WriteAsync(DeviceTag tag, double value, CancellationToken ct)
    {
        if (_session is null) return false;
        var raw = tag.RemoveScaling(value);
        object typed = tag.DataType switch
        {
            TagDataType.Boolean => raw > 0.5,
            TagDataType.Int16 => (short)raw,
            TagDataType.UInt16 => (ushort)raw,
            TagDataType.Int32 => (int)raw,
            TagDataType.UInt32 => (uint)raw,
            TagDataType.Float32 => (float)raw,
            _ => raw
        };
        var write = new WriteValueCollection { new WriteValue { NodeId = NodeId.Parse(tag.Address), AttributeId = Attributes.Value, Value = new DataValue(new Variant(typed)) } };
        var res = await _session.WriteAsync(null, write, ct);
        return StatusCode.IsGood(res.Results[0]);
    }

    public override async ValueTask DisposeAsync()
    {
        if (_session is not null)
        {
            try { await _session.CloseAsync(); } catch (ServiceResultException) { }
            _session.Dispose();
        }
    }
}

/// <summary>
/// MQTT (گیت‌وی‌ها، سنسورهای بی‌سیم، Sparkplug ساده): آدرس تگ «topic» یا «topic|$.json.path».
/// نوشتن با انتشار روی همان topic (یا topic/set در صورت تنظیم writeSuffix).
/// </summary>
public sealed class MqttConnector(Device device, IReadOnlyList<DeviceTag> tags) : ConnectorBase(device, tags)
{
    private IMqttClient? _client;
    public override bool IsConnected => _client?.IsConnected == true;
    public override bool SupportsPolling => false;

    private static (string Topic, string? Path) Split(string address)
    {
        var p = address.Split('|', 2);
        return (p[0].Trim(), p.Length > 1 ? p[1].Trim() : null);
    }

    public override async Task ConnectAsync(CancellationToken ct)
    {
        var uri = new Uri(Device.Endpoint.Contains("://") ? Device.Endpoint : "mqtt://" + Device.Endpoint);
        _client = new MqttClientFactory().CreateMqttClient();
        var builder = new MqttClientOptionsBuilder()
            .WithTcpServer(uri.Host, uri.Port > 0 ? uri.Port : 1883)
            .WithClientId(Opt("clientId", "novinerp-" + Device.Code) + "-" + Environment.ProcessId)
            .WithCleanSession();
        if (Options.TryGetValue("user", out var user)) builder = builder.WithCredentials(user, Opt("password", ""));
        if (uri.Scheme is "mqtts" or "ssl") builder = builder.WithTlsOptions(o => o.UseTls());

        _client.ApplicationMessageReceivedAsync += e =>
        {
            var topic = e.ApplicationMessage.Topic;
            var payload = Encoding.UTF8.GetString(e.ApplicationMessage.Payload);
            foreach (var tag in Tags)
            {
                var (t, path) = Split(tag.Address);
                if (!MqttTopicMatches(t, topic)) continue;
                var text = path is null ? payload : JsonPath(payload, path);
                if (text is null) continue;
                Publish(Text(tag, text.Trim('"')));
            }
            return Task.CompletedTask;
        };
        await _client.ConnectAsync(builder.Build(), ct);
        var qos = OptInt("qos", 0) switch { 1 => MQTTnet.Protocol.MqttQualityOfServiceLevel.AtLeastOnce, 2 => MQTTnet.Protocol.MqttQualityOfServiceLevel.ExactlyOnce, _ => MQTTnet.Protocol.MqttQualityOfServiceLevel.AtMostOnce };
        foreach (var topic in Tags.Select(t => Split(t.Address).Topic).Distinct())
            await _client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder().WithTopicFilter(f => f.WithTopic(topic).WithQualityOfServiceLevel(qos)).Build(), ct);
    }

    public static bool MqttTopicMatches(string filter, string topic)
    {
        var f = filter.Split('/');
        var t = topic.Split('/');
        for (var i = 0; i < f.Length; i++)
        {
            if (f[i] == "#") return true;
            if (i >= t.Length) return false;
            if (f[i] != "+" && f[i] != t[i]) return false;
        }
        return f.Length == t.Length;
    }

    public override Task<IReadOnlyList<TagReading>> ReadAsync(IReadOnlyList<DeviceTag> tags, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<TagReading>>([]);

    public override Task<bool> WriteAsync(DeviceTag tag, double value, CancellationToken ct) =>
        WriteTextAsync(tag, tag.RemoveScaling(value).ToString(CultureInfo.InvariantCulture), ct);

    public override async Task<bool> WriteTextAsync(DeviceTag tag, string value, CancellationToken ct)
    {
        if (_client is null) return false;
        var topic = Split(tag.Address).Topic + Opt("writeSuffix", "");
        var res = await _client.PublishAsync(new MqttApplicationMessageBuilder().WithTopic(topic).WithPayload(value).Build(), ct);
        return res.IsSuccess;
    }

    public override async ValueTask DisposeAsync()
    {
        if (_client is null) return;
        try { await _client.DisconnectAsync(); } catch (Exception) { /* ignore */ }
        _client.Dispose();
    }
}

/// <summary>Siemens S7 (S7-200/300/400/1200/1500) با پروتکل ISO-on-TCP. آدرس: DB1.DBD0 / DB1.DBW4 / DB1.DBX0.1 / M0.0 / I0.0 / Q0.0</summary>
public sealed class S7Connector(Device device, IReadOnlyList<DeviceTag> tags) : ConnectorBase(device, tags)
{
    private Plc? _plc;
    public override bool IsConnected => _plc?.IsConnected == true;

    public override async Task ConnectAsync(CancellationToken ct)
    {
        var cpu = Enum.TryParse<CpuType>(Opt("cpu", "S71200"), true, out var c) ? c : CpuType.S71200;
        _plc = new Plc(cpu, Device.Endpoint.Replace("s7://", "", StringComparison.OrdinalIgnoreCase), (short)OptInt("rack", 0), (short)OptInt("slot", 1));
        await _plc.OpenAsync(ct);
    }

    public override async Task<IReadOnlyList<TagReading>> ReadAsync(IReadOnlyList<DeviceTag> tags, CancellationToken ct)
    {
        var results = new List<TagReading>(tags.Count);
        foreach (var tag in tags)
        {
            try
            {
                var v = await _plc!.ReadAsync(tag.Address, ct);
                double raw = v switch
                {
                    uint u when tag.DataType == TagDataType.Float32 => BitConverter.Int32BitsToSingle(unchecked((int)u)),
                    uint u when tag.DataType == TagDataType.Int32 => unchecked((int)u),
                    ushort s when tag.DataType == TagDataType.Int16 => unchecked((short)s),
                    _ => ToDouble(v)
                };
                results.Add(Good(tag, raw));
            }
            catch (Exception ex) when (ex is PlcException or InvalidAddressException or ArgumentException)
            {
                results.Add(Bad(tag));
            }
        }
        return results;
    }

    public override async Task<bool> WriteAsync(DeviceTag tag, double value, CancellationToken ct)
    {
        if (_plc is null) return false;
        var raw = tag.RemoveScaling(value);
        object typed = tag.DataType switch
        {
            TagDataType.Boolean => raw > 0.5,
            TagDataType.Int16 => unchecked((ushort)(short)raw),
            TagDataType.UInt16 => (ushort)raw,
            TagDataType.Int32 => unchecked((uint)(int)raw),
            TagDataType.UInt32 => (uint)raw,
            TagDataType.Float32 => unchecked((uint)BitConverter.SingleToInt32Bits((float)raw)),
            _ => raw
        };
        await _plc.WriteAsync(tag.Address, typed, ct);
        return true;
    }

    public override ValueTask DisposeAsync()
    {
        _plc?.Close();
        return ValueTask.CompletedTask;
    }
}

/// <summary>HTTP/REST: خواندن دوره‌ای یک API که JSON برمی‌گرداند؛ آدرس تگ مسیر JSON است ($.data.temp). نوشتن با POST.</summary>
public sealed class HttpConnector(Device device, IReadOnlyList<DeviceTag> tags, HttpClient http) : ConnectorBase(device, tags)
{
    private bool _ok;
    public override bool IsConnected => _ok;

    public override async Task ConnectAsync(CancellationToken ct)
    {
        if (Options.TryGetValue("token", out var token))
            http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var res = await http.GetAsync(Device.Endpoint, ct);
        res.EnsureSuccessStatusCode();
        _ok = true;
    }

    public override async Task<IReadOnlyList<TagReading>> ReadAsync(IReadOnlyList<DeviceTag> tags, CancellationToken ct)
    {
        var json = await http.GetStringAsync(Device.Endpoint, ct);
        return tags.Select(t => JsonPath(json, t.Address) is { } text ? Text(t, text) : Bad(t)).ToList();
    }

    public override async Task<bool> WriteAsync(DeviceTag tag, double value, CancellationToken ct)
    {
        var url = Opt("writeUrl", Device.Endpoint);
        using var res = await http.PostAsync(url, new StringContent(
            $"{{\"tag\":\"{tag.Name}\",\"address\":\"{tag.Address}\",\"value\":{tag.RemoveScaling(value).ToString(CultureInfo.InvariantCulture)}}}",
            Encoding.UTF8, "application/json"), ct);
        return res.IsSuccessStatusCode;
    }
}

/// <summary>
/// پورت سریال ASCII (باسکول، بارکدخوان، دستگاه‌های قدیمی): هر خط دریافتی با Regex تگ‌ها تطبیق داده می‌شود؛
/// آدرس تگ یک Regex با یک گروه است، مثلاً WT:\s*([\d.]+)
/// </summary>
public sealed class SerialAsciiConnector(Device device, IReadOnlyList<DeviceTag> tags) : ConnectorBase(device, tags)
{
    private SerialPort? _port;
    public override bool IsConnected => _port?.IsOpen == true;
    public override bool SupportsPolling => false;

    public override Task ConnectAsync(CancellationToken ct)
    {
        _port = new SerialPort(Device.Endpoint, OptInt("baud", 9600),
            Enum.TryParse<Parity>(Opt("parity", "None"), true, out var p) ? p : Parity.None, OptInt("dataBits", 8),
            OptInt("stopBits", 1) == 2 ? StopBits.Two : StopBits.One) { NewLine = Opt("newLine", "\r\n").Replace("\\r", "\r").Replace("\\n", "\n"), ReadTimeout = 2000 };
        var regexes = Tags.Select(t => (Tag: t, Regex: new Regex(t.Address, RegexOptions.Compiled))).ToList();
        _port.DataReceived += (_, _) =>
        {
            try
            {
                while (_port.BytesToRead > 0)
                {
                    var line = _port.ReadLine();
                    foreach (var (tag, regex) in regexes)
                    {
                        var m = regex.Match(line);
                        if (m.Success) Publish(Text(tag, m.Groups.Count > 1 ? m.Groups[1].Value : m.Value));
                    }
                }
            }
            catch (TimeoutException) { }
            catch (InvalidOperationException) { }
        };
        _port.Open();
        return Task.CompletedTask;
    }

    public override Task<IReadOnlyList<TagReading>> ReadAsync(IReadOnlyList<DeviceTag> tags, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<TagReading>>([]);

    public override Task<bool> WriteAsync(DeviceTag tag, double value, CancellationToken ct) =>
        WriteTextAsync(tag, value.ToString(CultureInfo.InvariantCulture), ct);

    public override Task<bool> WriteTextAsync(DeviceTag tag, string value, CancellationToken ct)
    {
        if (_port is not { IsOpen: true }) return Task.FromResult(false);
        _port.WriteLine(value);
        return Task.FromResult(true);
    }

    public override ValueTask DisposeAsync()
    {
        _port?.Close();
        _port?.Dispose();
        return ValueTask.CompletedTask;
    }
}
