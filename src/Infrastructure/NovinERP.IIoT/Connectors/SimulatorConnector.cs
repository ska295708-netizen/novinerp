using System.Collections.Concurrent;
using NovinERP.Domain.Common;
using NovinERP.Domain.IIoT;

namespace NovinERP.IIoT.Connectors;

/// <summary>
/// شبیه‌ساز واقع‌گرای ماشین صنعتی برای دمو، آموزش و تست بدون سخت‌افزار:
/// شمارش سیکل بر اساس زمان واقعی، ضایعات تصادفی، خرابی‌های گاه‌به‌گاه با کد خطا،
/// دینامیک حرارتی نزدیک‌شونده به نقطه تنظیم، فرسایش تدریجی (افزایش لرزش)، توان و انرژی،
/// و پاسخ به فرمان‌های راه دور (شروع/توقف/توقف اضطراری/ریست/تغییر Setpoint).
/// </summary>
public sealed class SimulatorConnector(Device device, IReadOnlyList<DeviceTag> tags) : ConnectorBase(device, tags)
{
    private sealed class State
    {
        public readonly Lock Sync = new();
        public bool Running = true;
        public int Fault;
        public DateTime FaultUntil;
        public double CycleProgress;
        public long Good;
        public long Scrap;
        public double Temperature = 25;
        public double Setpoint;
        public double Pressure = 0;
        public double Vibration = 1.8;
        public double Wear;
        public double Power;
        public double Energy;
        public double LastCycle;
        public DateTime Last = DateTime.UtcNow;
        public readonly Random Rnd = new();
    }

    private static readonly ConcurrentDictionary<Guid, State> States = new();
    private bool _connected;

    public override bool IsConnected => _connected;

    public override Task ConnectAsync(CancellationToken ct)
    {
        var st = States.GetOrAdd(Device.Id, _ => new State());
        var sp = Tags.FirstOrDefault(t => t.Purpose == TagPurpose.Setpoint);
        lock (st.Sync)
        {
            if (st.Setpoint == 0) st.Setpoint = sp?.MaxValue * 0.9 ?? 200;
            if (st.Temperature < 30) st.Temperature = st.Setpoint * 0.97;
            if (st.Energy == 0) st.Energy = Tags.FirstOrDefault(t => t.Purpose == TagPurpose.Energy)?.LastValue ?? st.Rnd.Next(20_000, 90_000);
            var goodTag = Tags.FirstOrDefault(t => t.Purpose == TagPurpose.GoodCounter);
            if (st.Good == 0 && goodTag?.LastValue is > 0) st.Good = (long)goodTag.LastValue.Value;
            var scrapTag = Tags.FirstOrDefault(t => t.Purpose == TagPurpose.ScrapCounter);
            if (st.Scrap == 0 && scrapTag?.LastValue is > 0) st.Scrap = (long)scrapTag.LastValue.Value;
        }
        _connected = true;
        return Task.CompletedTask;
    }

    public override Task<IReadOnlyList<TagReading>> ReadAsync(IReadOnlyList<DeviceTag> tags, CancellationToken ct)
    {
        var st = States.GetOrAdd(Device.Id, _ => new State());
        var cycle = Math.Max(0.5, OptDouble("cycle", 30));
        var perCycle = Math.Max(1, OptInt("perCycle", 1));
        var scrapRate = OptDouble("scrapRate", 0.02);
        var downChance = OptDouble("downChance", 0.002);
        var ratedPower = tags.FirstOrDefault(t => t.Purpose == TagPurpose.Power)?.MaxValue / 1.2 ?? 15;
        var now = DateTime.UtcNow;
        var results = new List<TagReading>(tags.Count);

        lock (st.Sync)
        {
            var dt = Math.Clamp((now - st.Last).TotalSeconds, 0, 10);
            st.Last = now;
            var r = st.Rnd;

            // خرابی تصادفی و رفع خودکار
            if (st.Running && st.Fault == 0 && r.NextDouble() < downChance * dt)
            {
                st.Fault = new[] { 101, 201, 301, 101, 101 }[r.Next(5)];
                st.FaultUntil = now.AddSeconds(r.Next(40, 240));
            }
            if (st.Fault is > 0 and < 99 && now >= st.FaultUntil) st.Fault = 0;

            var active = st.Running && st.Fault == 0;
            if (active)
            {
                var actualCycle = cycle * (1.02 + r.NextDouble() * 0.18);
                st.LastCycle = actualCycle;
                st.CycleProgress += dt / actualCycle;
                while (st.CycleProgress >= 1)
                {
                    st.CycleProgress -= 1;
                    for (var i = 0; i < perCycle; i++)
                    {
                        if (r.NextDouble() < scrapRate) st.Scrap++;
                        else st.Good++;
                    }
                }
                st.Wear += dt / 3600.0 * 0.05;
            }

            var targetTemp = active ? st.Setpoint : Math.Max(25, st.Setpoint * 0.6);
            st.Temperature += (targetTemp - st.Temperature) * Math.Min(1, dt * 0.05) + (r.NextDouble() - 0.5) * 0.6;
            // گاهی جهش دمایی برای نمایش آلارم
            if (active && r.NextDouble() < 0.0008 * dt) st.Temperature = st.Setpoint * 1.08;
            st.Pressure = active ? 110 + Math.Sin(now.Second / 60.0 * Math.PI * 2) * 25 + (r.NextDouble() - 0.5) * 6 : Math.Max(0, st.Pressure - dt * 10);
            var vibBase = 1.6 + st.Wear;
            st.Vibration = active ? vibBase + Math.Abs(NextGaussian(r)) * 0.35 + (r.NextDouble() < 0.0005 * dt ? 5 : 0) : 0.2;
            st.Power = active ? ratedPower * (0.65 + r.NextDouble() * 0.3) : ratedPower * 0.08;
            st.Energy += st.Power * dt / 3600.0;

            foreach (var tag in tags)
            {
                double? value = tag.Purpose switch
                {
                    TagPurpose.GoodCounter => st.Good,
                    TagPurpose.ScrapCounter => st.Scrap,
                    TagPurpose.RunningState => active ? 1 : 0,
                    TagPurpose.FaultCode => st.Fault,
                    TagPurpose.Temperature => Math.Round(st.Temperature, 2),
                    TagPurpose.Pressure => Math.Round(st.Pressure, 2),
                    TagPurpose.Vibration => Math.Round(st.Vibration, 3),
                    TagPurpose.Power => Math.Round(st.Power, 2),
                    TagPurpose.Energy => Math.Round(st.Energy, 3),
                    TagPurpose.CycleTime => active ? Math.Round(st.LastCycle, 2) : 0,
                    TagPurpose.Speed => active ? Math.Round(3600 / Math.Max(1, st.LastCycle) * perCycle, 1) : 0,
                    TagPurpose.Current => Math.Round(st.Power * 1000 / 400 / 1.73, 2),
                    TagPurpose.Setpoint => st.Setpoint,
                    TagPurpose.Command => 0,
                    _ => Math.Round(50 + Math.Sin(now.Ticks / 1e8) * 10 + r.NextDouble(), 2)
                };
                results.Add(new TagReading(tag.Id, value, null, now, true));
            }
        }
        return Task.FromResult<IReadOnlyList<TagReading>>(results);
    }

    public override Task<bool> WriteAsync(DeviceTag tag, double value, CancellationToken ct)
    {
        var st = States.GetOrAdd(Device.Id, _ => new State());
        lock (st.Sync)
        {
            switch (tag.Purpose)
            {
                case TagPurpose.Setpoint:
                    st.Setpoint = value;
                    break;
                case TagPurpose.Command:
                    switch ((int)value)
                    {
                        case 1: if (st.Fault == 0) st.Running = true; break;          // Start
                        case 2: st.Running = false; break;                           // Stop
                        case 3: st.Fault = 0; break;                                 // Reset
                        case 99: st.Running = false; st.Fault = 99; st.FaultUntil = DateTime.MaxValue; break; // E-Stop
                    }
                    break;
                case TagPurpose.RunningState:
                    st.Running = value > 0.5;
                    break;
                default:
                    return Task.FromResult(false);
            }
        }
        return Task.FromResult(true);
    }

    private static double NextGaussian(Random r)
    {
        var u1 = 1.0 - r.NextDouble();
        var u2 = 1.0 - r.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Sin(2.0 * Math.PI * u2);
    }

    public override ValueTask DisposeAsync()
    {
        _connected = false;
        return ValueTask.CompletedTask;
    }
}
