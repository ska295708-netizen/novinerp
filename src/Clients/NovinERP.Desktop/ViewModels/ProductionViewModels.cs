using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.AspNetCore.SignalR.Client;
using NovinERP.Contracts;
using NovinERP.Desktop.Services;

namespace NovinERP.Desktop.ViewModels;

public sealed record Choice(string Value, string Text)
{
    public override string ToString() => Text;
}

public sealed partial class WorkOrdersViewModel : PageViewModel
{
    public override string Title => "دستورات کار تولید";
    public ObservableCollection<WorkOrderDto> Items { get; } = [];
    public ObservableCollection<WorkOrderOperationDto> Operations { get; } = [];
    public ObservableCollection<WorkOrderMaterialDto> Materials { get; } = [];
    public List<Choice> Statuses { get; } =
    [
        new("active", "فعال"), new("InProgress", "در حال تولید"), new("Released", "آزادشده"), new("Planned", "برنامه‌ریزی‌شده"),
        new("OnHold", "متوقف"), new("Completed", "تکمیل"), new("Closed", "بسته"), new("", "همه")
    ];
    public ObservableCollection<LookupItem> Products { get; } = [];

    [ObservableProperty] private Choice? _status;
    [ObservableProperty] private string? _search;
    [ObservableProperty] private WorkOrderDto? _selected;
    [ObservableProperty] private WorkOrderDetailDto? _detail;
    [ObservableProperty] private decimal _goodQty;
    [ObservableProperty] private decimal _scrapQty;
    [ObservableProperty] private WorkOrderOperationDto? _selectedOperation;
    [ObservableProperty] private LookupItem? _newProduct;
    [ObservableProperty] private decimal _newQty = 100;
    [ObservableProperty] private bool _showCreate;
    private readonly List<IDisposable> _subs = [];

    public bool CanReport => Session.Can(Permissions.Production.Report);
    public bool CanCreate => Session.Can(Permissions.Production.Create);

    public WorkOrdersViewModel() => _status = Statuses[0];

    public override async Task OnShownAsync()
    {
        await LoadAsync();
        if (Session.Api.Hub is { } hub)
            _subs.Add(hub.On<WorkOrderChangedDto>(LiveHub.WorkOrderChanged, w => Dispatcher.UIThread.Post(async () =>
            {
                var i = Items.ToList().FindIndex(x => x.Id == w.WorkOrderId);
                if (i >= 0) Items[i] = Items[i] with { GoodQty = w.GoodQty, ScrapQty = w.ScrapQty, ProgressPercent = w.ProgressPercent };
                if (Selected?.Id == w.WorkOrderId) await LoadDetailAsync();
            })));
    }

    public override void OnHidden()
    {
        foreach (var s in _subs) s.Dispose();
    }

    partial void OnStatusChanged(Choice? value) => _ = LoadAsync();
    partial void OnSelectedChanged(WorkOrderDto? value) => _ = LoadDetailAsync();

    [RelayCommand]
    private Task LoadAsync() => RunAsync(async () =>
    {
        var res = await Session.Api.GetWorkOrdersAsync(Status?.Value, Search, 1, 200);
        Items.Clear();
        foreach (var w in res.Items) Items.Add(w);
    });

    private Task LoadDetailAsync() => Selected is null ? Task.CompletedTask : RunAsync(async () =>
    {
        Detail = await Session.Api.GetWorkOrderAsync(Selected.Id);
        Operations.Clear();
        foreach (var o in Detail.Operations) Operations.Add(o);
        Materials.Clear();
        foreach (var m in Detail.Materials) Materials.Add(m);
        SelectedOperation = Operations.FirstOrDefault(o => o.Status is "Running" or "Ready") ?? Operations.LastOrDefault();
    });

    [RelayCommand]
    private Task ActionAsync(string action) => Selected is null ? Task.CompletedTask : RunAsync(async () =>
    {
        var r = await Session.Api.ChangeWorkOrderStatusAsync(Selected.Id, action);
        Message = r.Message;
        await LoadAsync();
        await LoadDetailAsync();
    });

    [RelayCommand]
    private Task ReportAsync() => Selected is null ? Task.CompletedTask : RunAsync(async () =>
    {
        var r = await Session.Api.ReportProductionAsync(new ProductionReportRequest(Selected.Id, SelectedOperation?.Id, GoodQty, ScrapQty, null, null, null, null, null, "ثبت از نسخه دسکتاپ", Source: "Desktop"));
        Message = r.Message;
        GoodQty = 0;
        ScrapQty = 0;
        await LoadDetailAsync();
    });

    [RelayCommand]
    private Task OpenCreateAsync() => RunAsync(async () =>
    {
        ShowCreate = !ShowCreate;
        if (Products.Count == 0)
            foreach (var p in await Session.Api.LookupAsync("items")) Products.Add(p);
    });

    [RelayCommand]
    private Task CreateAsync() => NewProduct is null ? Task.CompletedTask : RunAsync(async () =>
    {
        var r = await Session.Api.CreateWorkOrderAsync(new CreateWorkOrderRequest(NewProduct.Id, NewQty, null, DateTime.UtcNow.AddDays(7), "Normal", null, Release: true));
        Message = r.Message;
        ShowCreate = false;
        await LoadAsync();
    });
}

public sealed record QueueEntry(Guid Id, Guid WorkOrderId, string WorkOrder, string Item, string Name, int Sequence, string Status, string StatusTitle,
    decimal PlannedQty, decimal GoodQty, decimal ScrapQty, bool IsCurrent, string? WorkInstructions);

public sealed record ReasonEntry(Guid Id, string Code, string Name, string Category, bool IsPlanned, string? Color);

public sealed partial class TerminalViewModel : PageViewModel
{
    public override string Title => "ترمینال اپراتور";
    public ObservableCollection<MachineTile> Machines { get; } = [];
    public ObservableCollection<QueueEntry> Queue { get; } = [];
    public ObservableCollection<ReasonEntry> DowntimeReasons { get; } = [];
    [ObservableProperty] private MachineTile? _machine;
    [ObservableProperty] private QueueEntry? _current;
    [ObservableProperty] private decimal _good;
    [ObservableProperty] private decimal _scrap;
    [ObservableProperty] private bool _hasMachine;

    public override async Task OnShownAsync() => await RunAsync(async () =>
    {
        foreach (var m in await Session.Api.GetMachinesAsync()) Machines.Add(MachineTile.From(m));
        foreach (var r in await Session.Api.GetAsync<List<ReasonEntry>>("api/v1/production/downtime-reasons")) DowntimeReasons.Add(r);
        if (AppSettings.Current.TerminalMachineId is { } id) Machine = Machines.FirstOrDefault(m => m.Id == id);
    });

    partial void OnMachineChanged(MachineTile? value)
    {
        HasMachine = value is not null;
        if (value is null) return;
        AppSettings.Current.TerminalMachineId = value.Id;
        AppSettings.Current.Save();
        _ = LoadQueueAsync();
    }

    private Task LoadQueueAsync() => Machine is null ? Task.CompletedTask : RunAsync(async () =>
    {
        var q = await Session.Api.GetAsync<List<QueueEntry>>($"api/v1/production/machine/{Machine.Id}/queue");
        Queue.Clear();
        foreach (var e in q) Queue.Add(e);
        Current = Queue.FirstOrDefault(e => e.IsCurrent);
    });

    [RelayCommand]
    private Task StartQueuedAsync(QueueEntry entry) => Op(entry.Id, "start");

    [RelayCommand]
    private Task OperationAsync(string action) => Current is null ? Task.CompletedTask : Op(Current.Id, action);

    private Task Op(Guid opId, string action) => RunAsync(async () =>
    {
        var r = await Session.Api.OperationActionAsync(new OperationActionRequest(opId, action, Machine?.Id));
        Message = r.Message;
        await LoadQueueAsync();
    });

    [RelayCommand]
    private void AddGood(string n) => Good += decimal.Parse(n);

    [RelayCommand]
    private Task ReportAsync() => Current is null ? Task.CompletedTask : RunAsync(async () =>
    {
        var r = await Session.Api.ReportProductionAsync(new ProductionReportRequest(Current.WorkOrderId, Current.Id, Good, Scrap, null, null, Machine?.Id, null, null, "ترمینال دسکتاپ", Source: "Terminal"));
        Message = r.Message;
        Good = 0;
        Scrap = 0;
        await LoadQueueAsync();
    });

    [RelayCommand]
    private Task DowntimeAsync(ReasonEntry reason) => Machine is null ? Task.CompletedTask : RunAsync(async () =>
    {
        var r = await Session.Api.ReportDowntimeAsync(new DowntimeRequest(Machine.Id, reason.Id, null, null, "ترمینال دسکتاپ"));
        Message = $"توقف ثبت شد: {reason.Name}";
    });

    [RelayCommand]
    private Task EndDowntimeAsync() => Machine is null ? Task.CompletedTask : RunAsync(async () =>
    {
        await Session.Api.PostAsync<OperationResult>($"api/v1/production/downtime/{Machine.Id}/end", null);
        Message = "توقف پایان یافت.";
    });
}

public sealed partial class InventoryViewModel : PageViewModel
{
    public override string Title => "موجودی انبار";
    public ObservableCollection<StockBalanceDto> Items { get; } = [];
    public ObservableCollection<LookupItem> ItemChoices { get; } = [];
    public ObservableCollection<LookupItem> Warehouses { get; } = [];
    public List<Choice> Types { get; } =
    [
        new("PurchaseReceipt", "رسید خرید"), new("SalesIssue", "حواله فروش"), new("Transfer", "انتقال"), new("AdjustmentIn", "تعدیل مثبت"),
        new("AdjustmentOut", "تعدیل منفی"), new("Scrap", "ضایعات"), new("ProductionIssue", "مصرف تولید")
    ];
    [ObservableProperty] private string? _search;
    [ObservableProperty] private string? _scanCode;
    [ObservableProperty] private string? _scanResult;
    [ObservableProperty] private Choice? _type;
    [ObservableProperty] private LookupItem? _postItem;
    [ObservableProperty] private LookupItem? _postWarehouse;
    [ObservableProperty] private LookupItem? _toWarehouse;
    [ObservableProperty] private decimal _postQty;
    [ObservableProperty] private string? _lot;
    public bool CanPost => Session.Can(Permissions.Inventory.Post);

    public InventoryViewModel() => _type = Types[0];

    public override async Task OnShownAsync()
    {
        await LoadAsync();
        await RunAsync(async () =>
        {
            foreach (var i in await Session.Api.LookupAsync("items")) ItemChoices.Add(i);
            foreach (var w in await Session.Api.LookupAsync("warehouses")) Warehouses.Add(w);
        });
    }

    [RelayCommand]
    private Task LoadAsync() => RunAsync(async () =>
    {
        Items.Clear();
        foreach (var s in await Session.Api.GetStockAsync(Search)) Items.Add(s);
    });

    [RelayCommand]
    private Task ScanAsync() => string.IsNullOrWhiteSpace(ScanCode) ? Task.CompletedTask : RunAsync(async () =>
    {
        var r = await Session.Api.ScanAsync(ScanCode);
        ScanResult = $"{r.Code} — {r.Name}: موجودی {Ui.N(r.OnHand)} {r.Uom}  |  " + string.Join("  |  ", r.Balances.Select(b => $"{b.Warehouse} {b.Lot}: {Ui.N(b.Quantity)}"));
        ScanCode = "";
    });

    [RelayCommand]
    private Task PostAsync() => PostItem is null || PostWarehouse is null || Type is null ? Task.CompletedTask : RunAsync(async () =>
    {
        var r = await Session.Api.PostInventoryAsync(new InventoryPostRequest(Type.Value, PostItem.Id, PostWarehouse.Id, PostQty, null, ToWarehouse?.Id, Lot));
        Message = r.Message;
        PostQty = 0;
        await LoadAsync();
    });
}
