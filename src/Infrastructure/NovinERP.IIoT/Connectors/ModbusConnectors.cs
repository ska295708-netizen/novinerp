using System.Globalization;
using System.IO.Ports;
using System.Net;
using System.Net.Sockets;
using FluentModbus;
using NovinERP.Domain.Common;
using NovinERP.Domain.IIoT;

namespace NovinERP.IIoT.Connectors;

/// <summary>
/// آدرس‌دهی Modbus: HR:40001 (Holding) | IR:30001 (Input) | CO:1 (Coil) | DI:10001 (Discrete) — با پشتیبانی از .bit برای رجیستر
/// (مثلاً HR:40010.3) و ترتیب بایت ABCD / CDAB / BADC / DCBA برای مقادیر ۳۲ و ۶۴ بیتی.
/// </summary>
public readonly record struct ModbusAddress(char Area, int Offset, int? Bit)
{
    public static ModbusAddress Parse(string address)
    {
        var a = address.Trim().ToUpperInvariant();
        var area = 'H';
        if (a.Contains(':'))
        {
            var p = a.Split(':', 2);
            area = p[0] switch { "HR" or "4X" => 'H', "IR" or "3X" => 'I', "CO" or "0X" => 'C', "DI" or "1X" => 'D', _ => throw new FormatException($"ناحیه Modbus نامعتبر: {p[0]}") };
            a = p[1];
        }
        int? bit = null;
        if (a.Contains('.'))
        {
            var p = a.Split('.', 2);
            bit = int.Parse(p[1], CultureInfo.InvariantCulture);
            a = p[0];
        }
        var number = int.Parse(a, CultureInfo.InvariantCulture);
        // پشتیبانی از آدرس‌دهی سبک Modicon (40001 → 0)
        var offset = number switch
        {
            >= 400001 => number - 400001,
            >= 300001 when area == 'I' => number - 300001,
            >= 40001 and < 50000 when area == 'H' => number - 40001,
            >= 30001 and < 40000 when area == 'I' => number - 30001,
            >= 10001 and < 20000 when area == 'D' => number - 10001,
            >= 1 when area is 'C' or 'D' => number - 1,
            _ => number
        };
        return new ModbusAddress(area, offset, bit);
    }

    public static int RegisterCount(TagDataType t) => t switch
    {
        TagDataType.Int32 or TagDataType.UInt32 or TagDataType.Float32 => 2,
        TagDataType.Float64 => 4,
        TagDataType.String => 10,
        _ => 1
    };
}

public abstract class ModbusConnectorBase(Device device, IReadOnlyList<DeviceTag> tags) : ConnectorBase(device, tags)
{
    protected abstract ModbusClient Client { get; }
    protected int UnitId => OptInt("unitId", 1);
    private string ByteOrder => Opt("byteOrder", "ABCD").ToUpperInvariant();
    private readonly SemaphoreSlim _lock = new(1, 1);

    public override async Task<IReadOnlyList<TagReading>> ReadAsync(IReadOnlyList<DeviceTag> tags, CancellationToken ct)
    {
        var results = new List<TagReading>(tags.Count);
        await _lock.WaitAsync(ct);
        try
        {
            foreach (var tag in tags)
            {
                try
                {
                    var addr = ModbusAddress.Parse(tag.Address);
                    double raw;
                    switch (addr.Area)
                    {
                        case 'C':
                            raw = (Client.ReadCoils(UnitId, addr.Offset, 1)[0] & 1) == 1 ? 1 : 0;
                            break;
                        case 'D':
                            raw = (Client.ReadDiscreteInputs(UnitId, addr.Offset, 1)[0] & 1) == 1 ? 1 : 0;
                            break;
                        default:
                            var count = ModbusAddress.RegisterCount(tag.DataType);
                            var regs = addr.Area == 'I'
                                ? Client.ReadInputRegisters<ushort>(UnitId, addr.Offset, count).ToArray()
                                : Client.ReadHoldingRegisters<ushort>(UnitId, addr.Offset, count).ToArray();
                            if (tag.DataType == TagDataType.String)
                            {
                                var bytes = regs.SelectMany(r => new[] { (byte)(r >> 8), (byte)(r & 0xFF) }).TakeWhile(b => b != 0).ToArray();
                                results.Add(Text(tag, System.Text.Encoding.ASCII.GetString(bytes)));
                                continue;
                            }
                            raw = Decode(regs, tag.DataType, addr.Bit);
                            break;
                    }
                    results.Add(Good(tag, raw));
                }
                catch (Exception ex) when (ex is ModbusException or FormatException or ArgumentException)
                {
                    results.Add(Bad(tag));
                }
            }
        }
        finally { _lock.Release(); }
        return results;
    }

    public override async Task<bool> WriteAsync(DeviceTag tag, double value, CancellationToken ct)
    {
        var addr = ModbusAddress.Parse(tag.Address);
        var raw = tag.RemoveScaling(value);
        await _lock.WaitAsync(ct);
        try
        {
            switch (addr.Area)
            {
                case 'C':
                    Client.WriteSingleCoil(UnitId, addr.Offset, raw > 0.5);
                    return true;
                case 'H':
                    var regs = Encode(raw, tag.DataType);
                    if (regs.Length == 1) Client.WriteSingleRegister(UnitId, addr.Offset, regs[0]);
                    else Client.WriteMultipleRegisters(UnitId, addr.Offset, regs);
                    return true;
                default:
                    return false; // IR و DI فقط خواندنی هستند
            }
        }
        finally { _lock.Release(); }
    }

    private ushort[] Order(ushort[] regs)
    {
        // ورودی به ترتیب رجیسترهای دستگاه؛ خروجی به ترتیب Big-Endian کلمه‌ها (ABCD)
        return ByteOrder switch
        {
            "CDAB" => regs.Reverse().ToArray(),
            "BADC" => regs.Select(Swap).ToArray(),
            "DCBA" => regs.Reverse().Select(Swap).ToArray(),
            _ => regs
        };
        static ushort Swap(ushort v) => (ushort)((v << 8) | (v >> 8));
    }

    public double Decode(ushort[] regs, TagDataType type, int? bit)
    {
        if (bit.HasValue) return (regs[0] >> bit.Value & 1) == 1 ? 1 : 0;
        var r = type is TagDataType.Int16 or TagDataType.UInt16 or TagDataType.Boolean ? regs : Order(regs);
        var bytes = r.SelectMany(x => new[] { (byte)(x >> 8), (byte)(x & 0xFF) }).ToArray();
        if (BitConverter.IsLittleEndian) Array.Reverse(bytes);
        return type switch
        {
            TagDataType.Boolean => regs[0] != 0 ? 1 : 0,
            TagDataType.Int16 => (short)regs[0],
            TagDataType.UInt16 => regs[0],
            TagDataType.Int32 => BitConverter.ToInt32(bytes, 0),
            TagDataType.UInt32 => BitConverter.ToUInt32(bytes, 0),
            TagDataType.Float32 => BitConverter.ToSingle(bytes, 0),
            TagDataType.Float64 => BitConverter.ToDouble(bytes, 0),
            _ => regs[0]
        };
    }

    public ushort[] Encode(double value, TagDataType type)
    {
        byte[] bytes = type switch
        {
            TagDataType.Int32 => BitConverter.GetBytes((int)Math.Round(value)),
            TagDataType.UInt32 => BitConverter.GetBytes((uint)Math.Round(value)),
            TagDataType.Float32 => BitConverter.GetBytes((float)value),
            TagDataType.Float64 => BitConverter.GetBytes(value),
            TagDataType.Int16 => BitConverter.GetBytes((short)Math.Round(value)),
            _ => BitConverter.GetBytes((ushort)Math.Round(value))
        };
        if (BitConverter.IsLittleEndian) Array.Reverse(bytes);
        var regs = new ushort[bytes.Length / 2];
        for (var i = 0; i < regs.Length; i++) regs[i] = (ushort)(bytes[i * 2] << 8 | bytes[i * 2 + 1]);
        if (regs.Length == 1) return regs;
        // تبدیل معکوس ترتیب
        return ByteOrder switch
        {
            "CDAB" => regs.Reverse().ToArray(),
            "BADC" => regs.Select(v => (ushort)((v << 8) | (v >> 8))).ToArray(),
            "DCBA" => regs.Reverse().Select(v => (ushort)((v << 8) | (v >> 8))).ToArray(),
            _ => regs
        };
    }
}

public sealed class ModbusTcpConnector(Device device, IReadOnlyList<DeviceTag> tags) : ModbusConnectorBase(device, tags)
{
    private readonly ModbusTcpClient _client = new() { ConnectTimeout = 3000, ReadTimeout = 3000, WriteTimeout = 3000 };
    protected override ModbusClient Client => _client;
    public override bool IsConnected => _client.IsConnected;

    public override Task ConnectAsync(CancellationToken ct)
    {
        var endpoint = Device.Endpoint.Replace("modbus://", "", StringComparison.OrdinalIgnoreCase).Replace("tcp://", "", StringComparison.OrdinalIgnoreCase);
        var parts = endpoint.Split(':');
        var host = parts[0];
        var port = parts.Length > 1 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : 502;
        var ip = IPAddress.TryParse(host, out var parsed) ? parsed : Dns.GetHostAddresses(host).First(a => a.AddressFamily == AddressFamily.InterNetwork);
        _client.Connect(new IPEndPoint(ip, port), ModbusEndianness.BigEndian);
        return Task.CompletedTask;
    }

    public override ValueTask DisposeAsync()
    {
        try { _client.Disconnect(); } catch (Exception) { /* ignore */ }
        _client.Dispose();
        return ValueTask.CompletedTask;
    }
}

public sealed class ModbusRtuConnector(Device device, IReadOnlyList<DeviceTag> tags) : ModbusConnectorBase(device, tags)
{
    private ModbusRtuClient? _client;
    protected override ModbusClient Client => _client ?? throw new InvalidOperationException("Not connected");
    public override bool IsConnected => _client?.IsConnected == true;

    public override Task ConnectAsync(CancellationToken ct)
    {
        _client = new ModbusRtuClient
        {
            BaudRate = OptInt("baud", 9600),
            Parity = Enum.TryParse<Parity>(Opt("parity", "None"), true, out var p) ? p : Parity.None,
            StopBits = OptInt("stopBits", 1) == 2 ? StopBits.Two : StopBits.One,
            ReadTimeout = OptInt("timeout", 1000),
            WriteTimeout = OptInt("timeout", 1000)
        };
        _client.Connect(Device.Endpoint.Replace("rtu://", "", StringComparison.OrdinalIgnoreCase), ModbusEndianness.BigEndian);
        return Task.CompletedTask;
    }

    public override ValueTask DisposeAsync()
    {
        _client?.Close();
        _client?.Dispose();
        return ValueTask.CompletedTask;
    }
}
