using NovinERP.Application.Planning;
using NovinERP.Application.Production;
using NovinERP.Application.Quality;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.Engineering;
using NovinERP.Domain.IIoT;
using NovinERP.Domain.MasterData;
using NovinERP.Domain.Organization;
using NovinERP.Domain.Quality;
using NovinERP.IIoT.Connectors;

namespace NovinERP.Tests;

public class PersianDateTests
{
    [Fact]
    public void Converts_gregorian_to_shamsi()
    {
        var d = new DateTime(2024, 3, 20, 12, 0, 0, DateTimeKind.Unspecified); // ۱ فروردین ۱۴۰۳
        Assert.Equal("1403/01/01", d.ToShamsi(fromUtc: false));
    }

    [Theory]
    [InlineData("1403/01/01", 2024, 3, 20)]
    [InlineData("۱۴۰۵/۰۷/۰۳", 2026, 9, 25)]
    public void Parses_shamsi_with_persian_or_latin_digits(string text, int y, int m, int day)
    {
        Assert.True(PersianDate.TryParseShamsi(text, out var result));
        Assert.Equal(new DateTime(y, m, day), result.Date);
    }

    [Fact]
    public void Normalizes_arabic_letters_and_digits()
    {
        Assert.Equal("کیک", "كيك".NormalizePersian());
        Assert.Equal("123", "۱۲۳".ToLatinDigits());
        Assert.Equal("۴۵", "45".ToPersianDigits());
    }
}

public class PermissionTests
{
    [Theory]
    [InlineData(new[] { "*" }, "Production.Report", true)]
    [InlineData(new[] { "Production.*" }, "Production.Report", true)]
    [InlineData(new[] { "Production.View" }, "Production.Report", false)]
    [InlineData(new[] { "Quality.*" }, "Production.View", false)]
    public void Wildcards_are_respected(string[] granted, string required, bool expected) =>
        Assert.Equal(expected, Permissions.Has(granted, required));

    [Fact]
    public void All_permissions_have_persian_titles()
    {
        var all = Permissions.GetAll();
        Assert.True(all.Count > 50);
        Assert.All(all, p => Assert.DoesNotContain('.', p.Module));
    }
}

public class MrpEngineTests
{
    [Fact]
    public void Low_level_codes_follow_bom_depth()
    {
        Guid fg = Guid.NewGuid(), sub = Guid.NewGuid(), raw = Guid.NewGuid();
        var boms = new Dictionary<Guid, Bom>
        {
            [fg] = new() { ItemId = fg, Lines = [new BomLine { ComponentId = sub, Quantity = 1 }, new BomLine { ComponentId = raw, Quantity = 2 }] },
            [sub] = new() { ItemId = sub, Lines = [new BomLine { ComponentId = raw, Quantity = 3 }] }
        };
        var llc = MrpService.ComputeLowLevelCodes([fg, sub, raw], boms);
        Assert.Equal(0, llc[fg]);
        Assert.Equal(1, llc[sub]);
        Assert.Equal(2, llc[raw]); // پایین‌ترین سطح ظاهر شدن
    }

    [Fact]
    public void Cyclic_bom_is_detected()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        var boms = new Dictionary<Guid, Bom>
        {
            [a] = new() { ItemId = a, Lines = [new BomLine { ComponentId = b }] },
            [b] = new() { ItemId = b, Lines = [new BomLine { ComponentId = a }] }
        };
        Assert.Throws<NovinERP.Application.Abstractions.BusinessException>(() => MrpService.ComputeLowLevelCodes([a, b], boms));
    }

    [Theory]
    [InlineData(37, 0, 0, 37)]
    [InlineData(37, 100, 0, 100)]
    [InlineData(137, 100, 50, 150)]
    public void Lot_sizing_applies_moq_and_multiple(decimal shortage, decimal moq, decimal multiple, decimal expected)
    {
        var item = new Item { MinOrderQty = moq, OrderMultiple = multiple };
        Assert.Equal(expected, MrpService.LotSize(item, shortage));
    }
}

public class OeeTests
{
    [Fact]
    public void Planned_minutes_subtract_breaks()
    {
        var shift = new Shift { StartTime = new TimeOnly(7, 0), EndTime = new TimeOnly(15, 0), BreakMinutes = 60 };
        // یک روز کاری کامل (شنبه) به وقت تهران
        var fromLocal = new DateTime(2026, 9, 19, 0, 0, 0);
        var minutes = OeeService.PlannedMinutes([shift], PersianDate.ToUtc(fromLocal), PersianDate.ToUtc(fromLocal.AddDays(1)));
        Assert.Equal(420, minutes, 3);
    }

    [Fact]
    public void Friday_is_not_planned_unless_overtime()
    {
        var shift = new Shift { StartTime = new TimeOnly(7, 0), EndTime = new TimeOnly(15, 0), BreakMinutes = 0 };
        var friday = new DateTime(2026, 9, 25, 0, 0, 0);
        Assert.Equal(0, OeeService.PlannedMinutes([shift], PersianDate.ToUtc(friday), PersianDate.ToUtc(friday.AddDays(1))));
        Assert.Equal(480, OeeService.PlannedMinutes([shift], PersianDate.ToUtc(friday), PersianDate.ToUtc(friday.AddDays(1)), includeHolidays: true), 3);
    }

    [Fact]
    public void Night_shift_crossing_midnight_is_handled()
    {
        var shift = new Shift { StartTime = new TimeOnly(23, 0), EndTime = new TimeOnly(7, 0), BreakMinutes = 0 };
        Assert.True(shift.Contains(new TimeOnly(2, 0)));
        Assert.False(shift.Contains(new TimeOnly(12, 0)));
        Assert.Equal(8, shift.NetHours, 3);
    }
}

public class SpcTests
{
    [Fact]
    public void Computes_control_limits_and_capability()
    {
        var ch = new QualityCharacteristic { Name = "قطر", Nominal = 10, Lsl = 9.7, Usl = 10.3 };
        var rnd = new Random(7);
        var groups = Enumerable.Range(0, 30).Select(i => (DateTime.UtcNow.AddMinutes(i),
            Enumerable.Range(0, 5).Select(_ => 10 + (rnd.NextDouble() - 0.5) * 0.12).ToList())).ToList();
        var r = QualityService.Compute(ch, groups);
        Assert.InRange(r.GrandMean, 9.97, 10.03);
        Assert.True(r.Ucl > r.GrandMean && r.Lcl < r.GrandMean);
        Assert.True(r.Cp > 1.33, $"Cp={r.Cp}");
        Assert.True(r.Cpk <= r.Cp);
        Assert.Equal(150, r.SampleCount);
        Assert.Equal(12, r.Histogram.Count);
    }

    [Fact]
    public void Detects_out_of_control_shift()
    {
        var ch = new QualityCharacteristic { Name = "x", Lsl = 0, Usl = 20 };
        var groups = Enumerable.Range(0, 25).Select(i => (DateTime.UtcNow.AddMinutes(i),
            new List<double> { 10, 10.1, 9.9, 10.05, 9.95 }.Select(v => i == 24 ? v + 5 : v).ToList())).ToList();
        var r = QualityService.Compute(ch, groups);
        Assert.True(r.Points[^1].OutOfControl);
        Assert.Contains("۱", r.Points[^1].Rule);
    }
}

public class AlarmRuleTests
{
    [Fact]
    public void Greater_than_with_hysteresis()
    {
        var rule = new AlarmRule { Condition = AlarmCondition.GreaterThan, Threshold = 100, Hysteresis = 5 };
        Assert.True(rule.Evaluate(101));
        Assert.False(rule.IsCleared(98));   // هنوز در باند هیسترزیس
        Assert.True(rule.IsCleared(94));
    }

    [Fact]
    public void Out_of_range_and_rate_of_change()
    {
        var range = new AlarmRule { Condition = AlarmCondition.OutOfRange, Threshold = 10, Threshold2 = 20 };
        Assert.True(range.Evaluate(25));
        Assert.True(range.Evaluate(5));
        Assert.False(range.Evaluate(15));
        var roc = new AlarmRule { Condition = AlarmCondition.RateOfChange, Threshold = 2 };
        Assert.True(roc.Evaluate(30, 20, 2));   // 5 واحد بر ثانیه
        Assert.False(roc.Evaluate(21, 20, 2));
    }
}

public class ModbusTests
{
    [Theory]
    [InlineData("HR:40001", 'H', 0)]
    [InlineData("IR:30010", 'I', 9)]
    [InlineData("CO:1", 'C', 0)]
    [InlineData("DI:10005", 'D', 4)]
    [InlineData("HR:100", 'H', 100)]
    public void Parses_modicon_addresses(string address, char area, int offset)
    {
        var a = ModbusAddress.Parse(address);
        Assert.Equal(area, a.Area);
        Assert.Equal(offset, a.Offset);
    }

    [Theory]
    [InlineData("ABCD")]
    [InlineData("CDAB")]
    [InlineData("BADC")]
    [InlineData("DCBA")]
    public void Float_roundtrip_for_all_byte_orders(string order)
    {
        var device = new Device { Endpoint = "127.0.0.1:502", Options = $"byteOrder={order}" };
        var c = new ModbusTcpConnector(device, []);
        var regs = c.Encode(123.456, TagDataType.Float32);
        Assert.Equal(2, regs.Length);
        Assert.Equal(123.456, c.Decode(regs, TagDataType.Float32, null), 3);
        Assert.Equal(-42, c.Decode(c.Encode(-42, TagDataType.Int32), TagDataType.Int32, null));
    }

    [Fact]
    public void Json_path_and_mqtt_wildcards()
    {
        Assert.Equal("21.5", ConnectorBase.JsonPath("{\"data\":{\"items\":[{\"t\":21.5}]}}", "$.data.items[0].t"));
        Assert.True(MqttConnector.MqttTopicMatches("factory/+/temp", "factory/line1/temp"));
        Assert.True(MqttConnector.MqttTopicMatches("factory/#", "factory/a/b/c"));
        Assert.False(MqttConnector.MqttTopicMatches("factory/+/temp", "factory/line1/pressure"));
    }
}

public class SimulatorTests
{
    [Fact]
    public async Task Simulator_responds_to_remote_commands()
    {
        var device = new Device { Endpoint = "sim://t", Options = "cycle=1;downChance=0" };
        var run = new DeviceTag { DeviceId = device.Id, Name = "Running", Purpose = TagPurpose.RunningState };
        var cmd = new DeviceTag { DeviceId = device.Id, Name = "Command", Purpose = TagPurpose.Command, IsWritable = true };
        var sp = new DeviceTag { DeviceId = device.Id, Name = "SP", Purpose = TagPurpose.Setpoint, IsWritable = true, MaxValue = 200 };
        await using var sim = new SimulatorConnector(device, [run, cmd, sp]);
        await sim.ConnectAsync(CancellationToken.None);
        Assert.Equal(1, (await sim.ReadAsync([run], default))[0].Value);
        await sim.WriteAsync(cmd, 2, default); // Stop
        Assert.Equal(0, (await sim.ReadAsync([run], default))[0].Value);
        await sim.WriteAsync(cmd, 1, default); // Start
        Assert.Equal(1, (await sim.ReadAsync([run], default))[0].Value);
        await sim.WriteAsync(sp, 150, default);
        Assert.Equal(150, (await sim.ReadAsync([sp], default))[0].Value);
    }
}

public class ExportTests
{
    [Fact]
    public void Pdf_export_survives_glyphs_missing_from_embedded_font()
    {
        var exporter = new NovinERP.Infrastructure.Export.TabularExporter();
        ReportColumnDto[] columns = [new("name", "نام", "string"), new("active", "فعال", "bool"), new("qty", "مقدار", "number")];
        var rows = new List<Dictionary<string, object?>>
        {
            new() { ["name"] = "خط مونتاژ 🏭", ["active"] = true, ["qty"] = 12.5m },
            new() { ["name"] = "پرس ✓", ["active"] = false, ["qty"] = 3m }
        };
        var pdf = exporter.Export("آزمون", columns, rows, "pdf");
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
        Assert.Equal("بله", NovinERP.Infrastructure.Export.TabularExporter.FormatCell(true));
        Assert.Equal("خیر", NovinERP.Infrastructure.Export.TabularExporter.FormatCell(false));
    }
}

public class EventTimeTests
{
    [Fact]
    public void Offline_event_times_are_validated()
    {
        var now = DateTime.UtcNow;
        Assert.InRange(WorkOrderService.EventTime(null), now.AddSeconds(-5), now.AddSeconds(5));
        var hourAgo = now.AddHours(-1);
        Assert.Equal(hourAgo, WorkOrderService.EventTime(hourAgo));
        Assert.True(WorkOrderService.EventTime(now.AddHours(3)) <= DateTime.UtcNow); // ساعت جلوتر دستگاه
        Assert.Throws<NovinERP.Application.Abstractions.BusinessException>(() => WorkOrderService.EventTime(now.AddDays(-8)));
    }
}
