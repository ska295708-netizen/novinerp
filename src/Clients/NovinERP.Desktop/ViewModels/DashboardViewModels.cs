using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Microsoft.AspNetCore.SignalR.Client;
using NovinERP.Contracts;
using NovinERP.Desktop.Services;
using SkiaSharp;

namespace NovinERP.Desktop.ViewModels;

public static class Ui
{
    public static IBrush StateBrush(string state) => new SolidColorBrush(Color.Parse(state switch
    {
        "Running" => "#16A34A", "Idle" => "#F59E0B", "Down" => "#DC2626", "Alarm" => "#B91C1C", "Setup" => "#0284C7", "Maintenance" => "#7C3AED", _ => "#94A3B8"
    }));

    public static IBrush OeeBrush(double v) => new SolidColorBrush(Color.Parse(v >= 85 ? "#16A34A" : v >= 65 ? "#F59E0B" : "#DC2626"));
    public static string N(double v, int d = 1) => v.ToString("#,0." + new string('#', d), System.Globalization.CultureInfo.InvariantCulture);
    public static string N(decimal v) => v.ToString("#,0.##", System.Globalization.CultureInfo.InvariantCulture);
    public static SolidColorPaint Paint(string hex) => new(SKColor.Parse(hex));
}

public sealed record KpiItem(string Title, string Value, string? Unit, string Footer, IBrush Accent);

public sealed partial class MachineTile : ObservableObject
{
    public Guid Id { get; init; }
    public string Name { get; init; } = "";
    public string Code { get; init; } = "";
    public string? WorkCenter { get; init; }
    [ObservableProperty] private string _state = "";
    [ObservableProperty] private string _stateTitle = "";
    [ObservableProperty] private IBrush _stateBrush = Brushes.Gray;
    [ObservableProperty] private string _oee = "";
    [ObservableProperty] private IBrush _oeeBrush = Brushes.Gray;
    [ObservableProperty] private string? _workOrder;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _tags = "";
    public Dictionary<Guid, TagValueDto> TagValues { get; } = [];

    public static MachineTile From(MachineStatusDto m)
    {
        var t = new MachineTile { Id = m.Id, Name = m.Name, Code = m.Code, WorkCenter = m.WorkCenter };
        t.Update(m);
        return t;
    }

    public void Update(MachineStatusDto m)
    {
        SetState(m.State, m.StateTitle);
        Oee = $"OEE {Ui.N(m.Oee)}٪";
        OeeBrush = Ui.OeeBrush(m.Oee);
        WorkOrder = m.CurrentWorkOrder is null ? "بدون دستور کار" : $"{m.CurrentWorkOrder} — {m.CurrentItem}";
        Progress = m.CurrentProgress ?? 0;
        foreach (var tag in m.Tags) TagValues[tag.TagId] = tag;
        RefreshTags();
    }

    public void SetState(string state, string title)
    {
        State = state;
        StateTitle = title;
        StateBrush = Ui.StateBrush(state);
    }

    public void Apply(TelemetryDto v)
    {
        if (!TagValues.TryGetValue(v.TagId, out var t)) return;
        TagValues[v.TagId] = t with { Value = v.Value, Timestamp = v.Timestamp };
        RefreshTags();
    }

    private void RefreshTags() => Tags = string.Join("   ", TagValues.Values
        .Where(t => t.Purpose is "Temperature" or "Pressure" or "Vibration" or "Power" or "CycleTime")
        .Select(t => $"{t.DisplayName ?? t.Name}: {Ui.N(t.Value ?? 0)} {t.Unit}"));
}

public sealed partial class DashboardViewModel : PageViewModel
{
    public override string Title => "داشبورد مدیریتی";
    public ObservableCollection<KpiItem> Kpis { get; } = [];
    public ObservableCollection<MachineTile> Machines { get; } = [];
    public ObservableCollection<WorkOrderDto> WorkOrders { get; } = [];
    public ObservableCollection<AlarmDto> Alarms { get; } = [];
    [ObservableProperty] private ISeries[] _productionSeries = [];
    [ObservableProperty] private Axis[] _productionAxes = [];
    [ObservableProperty] private ISeries[] _oeeSeries = [];
    [ObservableProperty] private ISeries[] _downtimeSeries = [];
    [ObservableProperty] private Axis[] _downtimeAxes = [];
    [ObservableProperty] private string _plantOee = "";
    [ObservableProperty] private string _updated = "";
    private readonly List<IDisposable> _subs = [];
    private DispatcherTimer? _timer;

    public override async Task OnShownAsync()
    {
        await LoadAsync();
        if (Session.Api.Hub is { } hub)
        {
            _subs.Add(hub.On<MachineStateChangedDto>(LiveHub.MachineState, s => Dispatcher.UIThread.Post(() =>
                Machines.FirstOrDefault(m => m.Id == s.MachineId)?.SetState(s.State, s.StateTitle))));
            _subs.Add(hub.On<List<TelemetryDto>>(LiveHub.Telemetry, values => Dispatcher.UIThread.Post(() =>
            {
                foreach (var v in values) Machines.FirstOrDefault(m => m.Id == v.MachineId)?.Apply(v);
            })));
        }
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _timer.Tick += async (_, _) => await LoadAsync();
        _timer.Start();
    }

    public override void OnHidden()
    {
        foreach (var s in _subs) s.Dispose();
        _timer?.Stop();
    }

    [RelayCommand]
    private Task LoadAsync() => RunAsync(async () =>
    {
        var d = await Session.Api.GetDashboardAsync();
        Kpis.Clear();
        foreach (var k in d.Kpis)
            Kpis.Add(new KpiItem(k.Title, Ui.N(k.Value), k.Unit, k.Change is { } c ? $"{(c >= 0 ? "▲" : "▼")} {Ui.N(Math.Abs(c))} نسبت به دیروز" : k.Target is { } t ? $"هدف: {Ui.N(t)}" : "",
                new SolidColorBrush(Color.Parse(k.Color switch { "success" => "#16A34A", "error" => "#DC2626", "warning" => "#EA580C", "info" => "#0284C7", "secondary" => "#7C3AED", _ => "#1D4ED8" }))));

        foreach (var m in d.Machines)
        {
            var tile = Machines.FirstOrDefault(x => x.Id == m.Id);
            if (tile is null) Machines.Add(MachineTile.From(m)); else tile.Update(m);
        }
        WorkOrders.Clear();
        foreach (var w in d.ActiveWorkOrders) WorkOrders.Add(w);
        Alarms.Clear();
        foreach (var a in d.ActiveAlarms) Alarms.Add(a);

        PlantOee = $"{Ui.N(d.PlantOee.Oee)}٪";
        ProductionSeries =
        [
            new ColumnSeries<double> { Name = "تولید سالم", Values = d.ProductionTrend.Select(p => p.Value).ToArray(), Fill = Ui.Paint("#16A34A"), Stroke = null, MaxBarWidth = 22 },
            new ColumnSeries<double> { Name = "ضایعات", Values = d.ProductionTrend.Select(p => p.Value2 ?? 0).ToArray(), Fill = Ui.Paint("#DC2626"), Stroke = null, MaxBarWidth = 22 }
        ];
        ProductionAxes = [new Axis { Labels = d.ProductionTrend.Select(p => p.Label).ToArray(), LabelsRotation = -30, TextSize = 11 }];
        OeeSeries =
        [
            new PieSeries<double> { Name = "دسترسی", Values = [d.PlantOee.Availability], Fill = Ui.Paint("#0284C7"), InnerRadius = 40 },
            new PieSeries<double> { Name = "عملکرد", Values = [d.PlantOee.Performance], Fill = Ui.Paint("#7C3AED"), InnerRadius = 40 },
            new PieSeries<double> { Name = "کیفیت", Values = [d.PlantOee.Quality], Fill = Ui.Paint("#16A34A"), InnerRadius = 40 }
        ];
        DowntimeSeries =
        [
            new RowSeries<double> { Name = "دقیقه", Values = d.DowntimePareto.Select(p => p.Value).ToArray(), Fill = Ui.Paint("#EF4444"), Stroke = null, MaxBarWidth = 18 }
        ];
        DowntimeAxes = [new Axis { Labels = d.DowntimePareto.Select(p => p.Label).ToArray(), TextSize = 11 }];
        Updated = "آخرین به‌روزرسانی: " + PersianDate.ToLocal(DateTime.UtcNow).ToString("HH:mm:ss");
    });
}

public sealed partial class MachinesViewModel : PageViewModel
{
    public override string Title => "پایش زنده ماشین‌آلات";
    public ObservableCollection<MachineTile> Machines { get; } = [];
    private readonly List<IDisposable> _subs = [];

    public override async Task OnShownAsync()
    {
        await RunAsync(async () =>
        {
            foreach (var m in await Session.Api.GetMachinesAsync()) Machines.Add(MachineTile.From(m));
        });
        if (Session.Api.Hub is { } hub)
        {
            _subs.Add(hub.On<MachineStateChangedDto>(LiveHub.MachineState, s => Dispatcher.UIThread.Post(() =>
                Machines.FirstOrDefault(m => m.Id == s.MachineId)?.SetState(s.State, s.StateTitle))));
            _subs.Add(hub.On<List<TelemetryDto>>(LiveHub.Telemetry, values => Dispatcher.UIThread.Post(() =>
            {
                foreach (var v in values) Machines.FirstOrDefault(m => m.Id == v.MachineId)?.Apply(v);
            })));
        }
    }

    public override void OnHidden()
    {
        foreach (var s in _subs) s.Dispose();
    }
}
