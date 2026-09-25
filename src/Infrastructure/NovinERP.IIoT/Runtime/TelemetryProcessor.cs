using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Common;
using NovinERP.Application.IIoT;
using NovinERP.Application.Maintenance;
using NovinERP.Application.Production;
using NovinERP.Contracts;
using NovinERP.Domain.Common;
using NovinERP.Domain.IIoT;
using NovinERP.Domain.Platform;
using NovinERP.Domain.Production;
using NovinERP.IIoT.Connectors;

namespace NovinERP.IIoT.Runtime;

/// <summary>
/// پردازشگر تله‌متری (قلب MES بلادرنگ):
/// کش زنده، Historian با Deadband، تجمیع ساعتی، پخش بلادرنگ، موتور آلارم (تأخیر، هیسترزیس، Stale)،
/// استنتاج وضعیت ماشین، ثبت خودکار توقفات، شمارش تولید از سنسور و ثبت خودکار گزارش تولید در دستور کار جاری.
/// </summary>
public sealed class TelemetryProcessor(TelemetryChannel channel, LiveTagCache cache, IServiceScopeFactory scopes, ILiveNotifier live,
    MaintenanceGate gate, IOptions<IIoTOptions> options, ILogger<TelemetryProcessor> logger) : BackgroundService
{
    private sealed class TagMeta
    {
        public required DeviceTag Tag;
        public Guid? MachineId;
        public double? LastStored;
        public DateTime LastStoredAt;
        public double? Last;
        public DateTime LastAt;
        public bool Dirty;
        public List<RuleState> Rules = [];
    }

    private sealed class RuleState
    {
        public required AlarmRule Rule;
        public DateTime? PendingSince;
        public Guid? ActiveAlarmId;
    }

    private sealed class MachineRuntime
    {
        public Guid Id;
        public double? LastGoodCounter;
        public double? LastScrapCounter;
        public decimal PendingGood;
        public decimal PendingScrap;
        public DateTime PendingSince = DateTime.UtcNow;
        public long PendingCycles;
        public bool? Running;
        public int Fault;
        public MachineState? ReportedState;
        public DateTime LastRunTick = DateTime.UtcNow;
        public double PendingRunHours;
    }

    private sealed class HourAgg
    {
        public DateTime Hour;
        public double Min = double.MaxValue, Max = double.MinValue, Sum, First = double.NaN, Last;
        public int Count;
    }

    private readonly Dictionary<Guid, TagMeta> _tags = new();
    private readonly Dictionary<Guid, MachineRuntime> _machines = new();
    private readonly ConcurrentDictionary<Guid, TelemetryDto> _broadcast = new();
    private readonly List<TagSample> _samples = [];
    private readonly Dictionary<Guid, HourAgg> _hourly = new();
    private readonly List<Func<IServiceProvider, Task>> _actions = [];
    private DateTime _lastMetaRefresh = DateTime.MinValue, _lastBroadcast = DateTime.MinValue, _lastTagDb = DateTime.MinValue,
        _lastSamples = DateTime.MinValue, _lastReport = DateTime.UtcNow, _lastStale = DateTime.MinValue, _lastAggFlush = DateTime.UtcNow;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        var generation = gate.Generation;
        using (await gate.BeginWorkAsync(stoppingToken)) await RefreshMetaAsync(stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var tick = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                tick.CancelAfter(TimeSpan.FromMilliseconds(250));
                try
                {
                    while (await channel.Reader.WaitToReadAsync(tick.Token))
                        while (channel.Reader.TryRead(out var r)) Process(r);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested) { }

                // در حالت نگهداری (بازیابی پشتیبان) چیزی در پایگاه داده نوشته نمی‌شود
                using var work = gate.TryBeginWork();
                if (work is null) continue;
                if (generation != gate.Generation)
                {
                    // داده‌ها از پشتیبان جایگزین شده‌اند: وضعیت حافظه‌ای کنار گذاشته و از نو خوانده می‌شود
                    generation = gate.Generation;
                    ResetState();
                    await RefreshMetaAsync(stoppingToken);
                    continue;
                }
                await FlushAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Telemetry processing error");
                await Task.Delay(1000, stoppingToken);
            }
        }
    }

    private void ResetState()
    {
        _tags.Clear();
        _machines.Clear();
        _broadcast.Clear();
        _samples.Clear();
        _hourly.Clear();
        _actions.Clear();
        _lastReport = _lastAggFlush = DateTime.UtcNow;
        _lastTagDb = _lastSamples = _lastStale = DateTime.MinValue;
    }

    private async Task RefreshMetaAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var tags = await db.DeviceTags.AsNoTracking().Include(t => t.Device).ToListAsync(ct);
        var rules = await db.AlarmRules.AsNoTracking().Where(r => r.IsEnabled).ToListAsync(ct);
        var activeAlarms = await db.Alarms.AsNoTracking().Where(a => a.State != AlarmState.Cleared && a.RuleId != null)
            .Select(a => new { a.RuleId, a.Id }).ToListAsync(ct);

        foreach (var t in tags)
        {
            if (!_tags.TryGetValue(t.Id, out var meta))
            {
                meta = new TagMeta { Tag = t, LastStored = t.LastValue, Last = t.LastValue, LastAt = t.LastValueAt ?? DateTime.MinValue };
                _tags[t.Id] = meta;
            }
            meta.Tag = t;
            meta.MachineId = t.Device?.MachineId;
            var existing = meta.Rules.ToDictionary(r => r.Rule.Id);
            meta.Rules = rules.Where(r => r.TagId == t.Id).Select(r => existing.TryGetValue(r.Id, out var s)
                ? new RuleState { Rule = r, PendingSince = s.PendingSince, ActiveAlarmId = s.ActiveAlarmId }
                : new RuleState { Rule = r, ActiveAlarmId = activeAlarms.FirstOrDefault(a => a.RuleId == r.Id)?.Id }).ToList();
            if (meta.MachineId is { } mid && !_machines.ContainsKey(mid)) _machines[mid] = new MachineRuntime { Id = mid };
        }
        foreach (var removed in _tags.Keys.Except(tags.Select(t => t.Id)).ToList()) _tags.Remove(removed);
        _lastMetaRefresh = DateTime.UtcNow;
    }

    private void Process(TagReading r)
    {
        cache.Set(r);
        if (!_tags.TryGetValue(r.TagId, out var meta)) return;
        var tag = meta.Tag;
        var prev = meta.Last;
        var prevAt = meta.LastAt;
        meta.Last = r.Value;
        meta.LastAt = r.Timestamp;
        meta.Dirty = true;

        _broadcast[r.TagId] = new TelemetryDto(tag.Id, tag.DeviceId, meta.MachineId, tag.DisplayName ?? tag.Name, r.Value, r.Text, r.Timestamp, r.Good);
        if (!r.Good || r.Value is null) return;
        var v = r.Value.Value;

        // Historian: حداقل فاصله زمانی + باند مرده
        if (tag.Historize)
        {
            var dueByTime = (r.Timestamp - meta.LastStoredAt).TotalSeconds >= options.Value.MinSampleIntervalSeconds;
            var bigChange = meta.LastStored is null || Math.Abs(v - meta.LastStored.Value) > Math.Max(tag.Deadband * 20, 1e-9) && tag.Purpose is TagPurpose.RunningState or TagPurpose.FaultCode;
            if ((dueByTime && (meta.LastStored is null || Math.Abs(v - meta.LastStored.Value) >= tag.Deadband)) || bigChange)
            {
                _samples.Add(new TagSample { TagId = tag.Id, Timestamp = r.Timestamp, Value = v, QualityGood = true });
                meta.LastStored = v;
                meta.LastStoredAt = r.Timestamp;
            }
        }

        // تجمیع ساعتی
        var hour = new DateTime(r.Timestamp.Year, r.Timestamp.Month, r.Timestamp.Day, r.Timestamp.Hour, 0, 0, DateTimeKind.Utc);
        if (!_hourly.TryGetValue(tag.Id, out var agg) || agg.Hour != hour)
        {
            if (agg is not null && agg.Count > 0) FlushAgg(tag.Id, agg);
            agg = new HourAgg { Hour = hour };
            _hourly[tag.Id] = agg;
        }
        if (double.IsNaN(agg.First)) agg.First = v;
        agg.Last = v;
        agg.Min = Math.Min(agg.Min, v);
        agg.Max = Math.Max(agg.Max, v);
        agg.Sum += v;
        agg.Count++;

        // منطق ماشین
        if (meta.MachineId is { } machineId && _machines.TryGetValue(machineId, out var m))
        {
            switch (tag.Purpose)
            {
                case TagPurpose.GoodCounter:
                    if (m.LastGoodCounter is { } lg)
                    {
                        var delta = v >= lg ? v - lg : v; // ریست شمارنده
                        if (delta is > 0 and < 100_000) { m.PendingGood += (decimal)delta; m.PendingCycles += (long)delta; }
                    }
                    m.LastGoodCounter = v;
                    break;
                case TagPurpose.ScrapCounter:
                    if (m.LastScrapCounter is { } ls)
                    {
                        var delta = v >= ls ? v - ls : v;
                        if (delta is > 0 and < 100_000) m.PendingScrap += (decimal)delta;
                    }
                    m.LastScrapCounter = v;
                    break;
                case TagPurpose.RunningState:
                    var running = v > 0.5;
                    if (m.Running == true) m.PendingRunHours += Math.Max(0, (r.Timestamp - m.LastRunTick).TotalHours);
                    m.LastRunTick = r.Timestamp;
                    m.Running = running;
                    EvaluateMachineState(m);
                    break;
                case TagPurpose.FaultCode:
                    m.Fault = (int)v;
                    EvaluateMachineState(m);
                    break;
            }
        }

        // موتور آلارم
        foreach (var rs in meta.Rules)
        {
            var rule = rs.Rule;
            if (rule.Condition == AlarmCondition.Stale) continue;
            if (rs.ActiveAlarmId is null)
            {
                var seconds = prev.HasValue ? Math.Max(0.001, (r.Timestamp - prevAt).TotalSeconds) : 1;
                if (rule.Evaluate(v, prev, seconds))
                {
                    rs.PendingSince ??= r.Timestamp;
                    if ((r.Timestamp - rs.PendingSince.Value).TotalSeconds >= rule.DelaySeconds)
                    {
                        var alarmId = Guid.CreateVersion7();
                        rs.ActiveAlarmId = alarmId;
                        rs.PendingSince = null;
                        var machineId2 = meta.MachineId;
                        var value = v;
                        _actions.Add(sp => RaiseAlarmAsync(sp, alarmId, rule, machineId2, value));
                    }
                }
                else rs.PendingSince = null;
            }
            else if (rule.IsCleared(v))
            {
                var id = rs.ActiveAlarmId.Value;
                rs.ActiveAlarmId = null;
                _actions.Add(sp => ClearAlarmAsync(sp, id));
            }
        }
    }

    private void EvaluateMachineState(MachineRuntime m)
    {
        if (m.Running is null) return;
        var state = m.Running.Value ? MachineState.Running : m.Fault == 99 ? MachineState.Alarm : m.Fault != 0 ? MachineState.Down : MachineState.Idle;
        if (m.ReportedState == state) return;
        var previous = m.ReportedState;
        m.ReportedState = state;
        var fault = m.Fault;
        _actions.Add(sp => ApplyMachineStateAsync(sp, m.Id, state, previous, fault));
    }

    // ------------------------------------------------------------------ Flush
    private async Task FlushAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        if ((now - _lastBroadcast).TotalMilliseconds >= options.Value.BroadcastIntervalMs && !_broadcast.IsEmpty)
        {
            var batch = _broadcast.Values.ToList();
            _broadcast.Clear();
            _lastBroadcast = now;
            await live.TelemetryAsync(batch);
        }

        if (_actions.Count == 0 && _samples.Count == 0 && (now - _lastTagDb).TotalSeconds < options.Value.TagDbUpdateSeconds
            && (now - _lastReport).TotalSeconds < options.Value.SensorReportIntervalSeconds && (now - _lastMetaRefresh).TotalSeconds < 30
            && (now - _lastStale).TotalSeconds < 15 && (now - _lastAggFlush).TotalSeconds < 60)
            return;

        using var scope = scopes.CreateScope();
        var sp = scope.ServiceProvider;
        SetSystem(sp);
        var db = sp.GetRequiredService<IAppDbContext>();
        db.AuditEnabled = false;

        // اقدامات صف‌شده (آلارم‌ها و وضعیت ماشین)
        if (_actions.Count > 0)
        {
            var actions = _actions.ToList();
            _actions.Clear();
            foreach (var a in actions)
            {
                try { await a(sp); }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Telemetry action failed"); }
            }
        }

        if (_samples.Count > 0 && (now - _lastSamples).TotalSeconds >= 2)
        {
            db.TagSamples.AddRange(_samples);
            _samples.Clear();
            _lastSamples = now;
            await db.SaveChangesAsync(ct);
        }

        if ((now - _lastTagDb).TotalSeconds >= options.Value.TagDbUpdateSeconds)
        {
            _lastTagDb = now;
            foreach (var meta in _tags.Values.Where(t => t.Dirty))
            {
                meta.Dirty = false;
                var live = cache.Get(meta.Tag.Id);
                if (live is null) continue;
                var (value, text, ts, good) = live.Value;
                await db.DeviceTags.Where(t => t.Id == meta.Tag.Id).ExecuteUpdateAsync(s => s
                    .SetProperty(t => t.LastValue, value).SetProperty(t => t.LastStringValue, text)
                    .SetProperty(t => t.LastValueAt, ts).SetProperty(t => t.LastQualityGood, good), ct);
            }
            await FlushMachineCountersAsync(db, ct);
        }

        if ((now - _lastAggFlush).TotalSeconds >= 60)
        {
            _lastAggFlush = now;
            foreach (var (tagId, agg) in _hourly.Where(h => h.Value.Count > 0)) FlushAgg(tagId, agg);
        }
        if (_pendingAggs.Count > 0) await SaveAggregatesAsync(db, ct);

        if ((now - _lastReport).TotalSeconds >= options.Value.SensorReportIntervalSeconds)
        {
            _lastReport = now;
            await ReportProductionAsync(sp, ct);
        }

        if ((now - _lastStale).TotalSeconds >= 15)
        {
            _lastStale = now;
            CheckStale(now);
        }

        if ((now - _lastMetaRefresh).TotalSeconds >= 30) await RefreshMetaAsync(ct);
    }

    private static void SetSystem(IServiceProvider sp) => sp.GetService<ISystemIdentityScope>()?.SetSystem("iiot");

    private readonly List<(Guid TagId, HourAgg Agg)> _pendingAggs = [];

    private void FlushAgg(Guid tagId, HourAgg agg) => _pendingAggs.Add((tagId, new HourAgg
    {
        Hour = agg.Hour, Min = agg.Min, Max = agg.Max, Sum = agg.Sum, First = agg.First, Last = agg.Last, Count = agg.Count
    }));

    private async Task SaveAggregatesAsync(IAppDbContext db, CancellationToken ct)
    {
        var list = _pendingAggs.ToList();
        _pendingAggs.Clear();
        foreach (var (tagId, a) in list)
        {
            var existing = await db.TagHourlyAggregates.FirstOrDefaultAsync(x => x.TagId == tagId && x.Hour == a.Hour, ct);
            if (existing is null)
            {
                db.TagHourlyAggregates.Add(new TagHourlyAggregate { TagId = tagId, Hour = a.Hour, Min = a.Min, Max = a.Max, Avg = a.Sum / a.Count, First = a.First, Last = a.Last, Count = a.Count });
            }
            else
            {
                existing.Min = Math.Min(existing.Min, a.Min);
                existing.Max = Math.Max(existing.Max, a.Max);
                existing.Last = a.Last;
                existing.Avg = a.Sum / a.Count;
                existing.Count = a.Count;
            }
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task FlushMachineCountersAsync(IAppDbContext db, CancellationToken ct)
    {
        foreach (var m in _machines.Values)
        {
            if (m.Running == true)
            {
                m.PendingRunHours += Math.Max(0, (DateTime.UtcNow - m.LastRunTick).TotalHours);
                m.LastRunTick = DateTime.UtcNow;
            }
            var hours = m.PendingRunHours;
            var cycles = m.PendingCycles;
            if (hours <= 0 && cycles <= 0) continue;
            m.PendingRunHours = 0;
            m.PendingCycles = 0;
            await db.Machines.Where(x => x.Id == m.Id).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.RunHours, x => x.RunHours + hours)
                .SetProperty(x => x.CycleCount, x => x.CycleCount + cycles)
                .SetProperty(x => x.TotalCount, x => x.TotalCount + cycles), ct);
        }
    }

    /// <summary>ثبت خودکار تولید از شمارنده‌های سنسور در عملیات جاری ماشین.</summary>
    private async Task ReportProductionAsync(IServiceProvider sp, CancellationToken ct)
    {
        var db = sp.GetRequiredService<IAppDbContext>();
        var auto = await db.AppSettings.Where(s => s.Key == "Production.AutoReportFromSensors").Select(s => s.Value).FirstOrDefaultAsync(ct);
        if (auto == "false") return;
        var service = sp.GetRequiredService<WorkOrderService>();
        foreach (var m in _machines.Values.Where(m => m.PendingGood > 0 || m.PendingScrap > 0))
        {
            var good = m.PendingGood;
            var scrap = m.PendingScrap;
            var since = m.PendingSince;
            m.PendingGood = 0;
            m.PendingScrap = 0;
            m.PendingSince = DateTime.UtcNow;
            var machine = await db.Machines.AsNoTracking().FirstOrDefaultAsync(x => x.Id == m.Id, ct);
            if (machine?.CurrentWorkOrderOperationId is not { } opId) continue;
            var op = await db.WorkOrderOperations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == opId, ct);
            if (op is null || op.Status is not (OperationStatus.Running or OperationStatus.Setup or OperationStatus.Ready or OperationStatus.Paused)) continue;
            try
            {
                await service.ReportProductionAsync(new ProductionReportRequest(op.WorkOrderId, op.Id, good, scrap, null, null, m.Id,
                    since, DateTime.UtcNow, "ثبت خودکار از سنسور", Source: "Sensor"), ct);
            }
            catch (Exception ex) when (ex is BusinessException or NotFoundException)
            {
                logger.LogWarning("Auto production report skipped for machine {Machine}: {Message}", machine.Name, ex.Message);
            }
            finally
            {
                if (db is DbContext ctx) ctx.ChangeTracker.Clear();
            }
        }
    }

    private void CheckStale(DateTime now)
    {
        foreach (var meta in _tags.Values)
        {
            foreach (var rs in meta.Rules.Where(r => r.Rule.Condition == AlarmCondition.Stale))
            {
                var stale = meta.LastAt == DateTime.MinValue || (now - meta.LastAt).TotalSeconds > rs.Rule.Threshold;
                if (stale && rs.ActiveAlarmId is null)
                {
                    var id = Guid.CreateVersion7();
                    rs.ActiveAlarmId = id;
                    var rule = rs.Rule;
                    var machineId = meta.MachineId;
                    _actions.Add(sp => RaiseAlarmAsync(sp, id, rule, machineId, null));
                }
                else if (!stale && rs.ActiveAlarmId is { } active)
                {
                    rs.ActiveAlarmId = null;
                    _actions.Add(sp => ClearAlarmAsync(sp, active));
                }
            }
        }
    }

    // ------------------------------------------------------------------ Actions
    private async Task RaiseAlarmAsync(IServiceProvider sp, Guid alarmId, AlarmRule rule, Guid? machineId, double? value)
    {
        var db = sp.GetRequiredService<IAppDbContext>();
        var alarm = new Alarm
        {
            Id = alarmId, RuleId = rule.Id, TagId = rule.TagId, MachineId = machineId, Severity = rule.Severity, Value = value.HasValue ? Math.Round(value.Value, 3) : null,
            Message = rule.Message ?? rule.Name, State = AlarmState.Active
        };
        db.Alarms.Add(alarm);
        await db.SaveChangesAsync();
        var alarms = sp.GetRequiredService<AlarmService>();
        var dto = (await alarms.ToDtosAsync([alarm]))[0];
        await live.AlarmRaisedAsync(dto);

        if (rule.Severity >= Severity.Major)
            await sp.GetRequiredService<NotificationService>().NotifyAsync($"آلارم {rule.Severity.Title()}: {dto.Machine}", alarm.Message,
                rule.Severity == Severity.Critical ? NotificationLevel.Error : NotificationLevel.Warning, "/alarms");
        if (rule.NotifyExternal && !string.IsNullOrWhiteSpace(rule.Recipients))
            await sp.GetRequiredService<IExternalNotifier>().SendAsync(rule.Recipients, $"آلارم نوین ERP - {dto.Machine}", $"{alarm.Message} (مقدار: {value})");
        await sp.GetRequiredService<IIntegrationEventPublisher>().PublishAsync(nameof(WebhookEvent.AlarmRaised),
            new { alarm.Id, alarm.Message, Severity = alarm.Severity.ToString(), dto.Machine, alarm.Value, alarm.RaisedAt });

        if (rule.CreateMaintenanceOrder && machineId.HasValue)
        {
            var open = await db.MaintenanceOrders.AnyAsync(o => o.MachineId == machineId && o.SourceAlarmId != null && (o.Status == CaseStatus.Open || o.Status == CaseStatus.InProgress));
            if (!open)
            {
                var res = await sp.GetRequiredService<MaintenanceService>().CreateRequestAsync(new MaintenanceRequestDto(machineId.Value,
                    $"بازرسی پیش‌بینانه: {rule.Name}", $"ایجاد خودکار از آلارم — {alarm.Message} (مقدار {value})", nameof(MaintenanceType.Predictive), nameof(Priority.High), false));
                var mo = await db.MaintenanceOrders.FindAsync(res.Id);
                if (mo is not null) { mo.SourceAlarmId = alarm.Id; await db.SaveChangesAsync(); }
            }
        }
        if (rule.MarkMachineDown && machineId.HasValue)
            await ApplyMachineStateAsync(sp, machineId.Value, MachineState.Alarm, null, 0);
    }

    private async Task ClearAlarmAsync(IServiceProvider sp, Guid alarmId)
    {
        var db = sp.GetRequiredService<IAppDbContext>();
        var alarm = await db.Alarms.FindAsync(alarmId);
        if (alarm is null) return;
        alarm.ClearedAt = DateTime.UtcNow;
        alarm.State = AlarmState.Cleared;
        await db.SaveChangesAsync();
        await live.AlarmChangedAsync((await sp.GetRequiredService<AlarmService>().ToDtosAsync([alarm]))[0]);
    }

    private async Task ApplyMachineStateAsync(IServiceProvider sp, Guid machineId, MachineState state, MachineState? previous, int faultCode)
    {
        var db = sp.GetRequiredService<IAppDbContext>();
        var machine = await db.Machines.AsNoTracking().FirstOrDefaultAsync(m => m.Id == machineId);
        if (machine is null) return;
        // وضعیت تعمیرات که توسط کاربر ثبت شده با توقف سنسور بازنویسی نمی‌شود
        if (machine.State == MachineState.Maintenance && state != MachineState.Running) return;
        var now = DateTime.UtcNow;
        await db.Machines.Where(m => m.Id == machineId).ExecuteUpdateAsync(s => s.SetProperty(m => m.State, state).SetProperty(m => m.StateSince, now));

        // ثبت خودکار توقف: فقط وقتی ماشین کار برنامه‌ریزی‌شده دارد یا خطا رخ داده است
        if (state is MachineState.Down or MachineState.Alarm || state == MachineState.Idle && machine.CurrentWorkOrderOperationId.HasValue)
        {
            var hasOpen = await db.DowntimeEvents.AnyAsync(d => d.MachineId == machineId && d.EndTime == null);
            if (!hasOpen)
            {
                var reason = faultCode != 0 ? await db.DowntimeReasons.Where(r => r.PlcFaultCode == faultCode).Select(r => (Guid?)r.Id).FirstOrDefaultAsync() : null;
                Guid? woId = machine.CurrentWorkOrderOperationId.HasValue
                    ? await db.WorkOrderOperations.Where(o => o.Id == machine.CurrentWorkOrderOperationId).Select(o => (Guid?)o.WorkOrderId).FirstOrDefaultAsync() : null;
                db.DowntimeEvents.Add(new DowntimeEvent { MachineId = machineId, StartTime = now, ReasonId = reason, FaultCode = faultCode == 0 ? null : faultCode,
                    Source = "Sensor", WorkOrderId = woId, SiteId = machine.SiteId, Remarks = faultCode == 0 ? "توقف بدون کد خطا — دلیل را ثبت کنید" : null });
                await db.SaveChangesAsync();
                if (state is MachineState.Down or MachineState.Alarm)
                    await sp.GetRequiredService<IIntegrationEventPublisher>().PublishAsync(nameof(WebhookEvent.MachineDown), new { Machine = machine.Code, FaultCode = faultCode, Time = now });
            }
        }
        else if (state == MachineState.Running)
        {
            await db.DowntimeEvents.Where(d => d.MachineId == machineId && d.EndTime == null && d.Source == "Sensor")
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.EndTime, now));
        }
        await live.MachineStateAsync(new MachineStateChangedDto(machineId, state.ToString(), state.Title(), now, machine.TotalCount));
    }
}

/// <summary>پاک‌سازی داده‌های قدیمی Historian.</summary>
public sealed class TelemetryRetentionJob(IServiceScopeFactory scopes, IOptions<IIoTOptions> options, ILogger<TelemetryRetentionJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
                var days = await db.AppSettings.Where(s => s.Key == "IIoT.HistoryRetentionDays").Select(s => s.Value).FirstOrDefaultAsync(stoppingToken);
                var retention = int.TryParse(days, out var d) ? d : options.Value.RetentionDays;
                var cutoff = DateTime.UtcNow.AddDays(-retention);
                var deleted = await db.TagSamples.Where(s => s.Timestamp < cutoff).ExecuteDeleteAsync(stoppingToken);
                var aggCutoff = DateTime.UtcNow.AddYears(-3);
                deleted += await db.TagHourlyAggregates.Where(s => s.Hour < aggCutoff).ExecuteDeleteAsync(stoppingToken);
                if (deleted > 0) logger.LogInformation("Telemetry retention removed {Count} rows", deleted);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Retention job failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
