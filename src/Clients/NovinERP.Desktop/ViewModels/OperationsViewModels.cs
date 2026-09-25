using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.AspNetCore.SignalR.Client;
using NovinERP.Contracts;
using NovinERP.Desktop.Services;

namespace NovinERP.Desktop.ViewModels;

public sealed partial class AlarmsViewModel : PageViewModel
{
    public override string Title => "مدیریت آلارم";
    public ObservableCollection<AlarmDto> Items { get; } = [];
    [ObservableProperty] private AlarmDto? _selected;
    [ObservableProperty] private bool _activeOnly = true;
    private readonly List<IDisposable> _subs = [];
    public bool CanAck => Session.Can(Permissions.IIoT.AckAlarms);

    public override async Task OnShownAsync()
    {
        await LoadAsync();
        if (Session.Api.Hub is { } hub)
        {
            _subs.Add(hub.On<AlarmDto>(LiveHub.AlarmRaised, a => Dispatcher.UIThread.Post(() => Items.Insert(0, a))));
            _subs.Add(hub.On<AlarmDto>(LiveHub.AlarmChanged, _ => Dispatcher.UIThread.Post(async () => await LoadAsync())));
        }
    }

    public override void OnHidden()
    {
        foreach (var s in _subs) s.Dispose();
    }

    partial void OnActiveOnlyChanged(bool value) => _ = LoadAsync();

    [RelayCommand]
    private Task LoadAsync() => RunAsync(async () =>
    {
        Items.Clear();
        foreach (var a in await Session.Api.GetAlarmsAsync(ActiveOnly)) Items.Add(a);
    });

    [RelayCommand]
    private Task AckAsync() => Selected is null ? Task.CompletedTask : RunAsync(async () =>
    {
        await Session.Api.AcknowledgeAlarmAsync(Selected.Id);
        await LoadAsync();
    }, "آلارم تأیید شد.");

    [RelayCommand]
    private Task AckAllAsync() => RunAsync(async () =>
    {
        var r = await Session.Api.PostAsync<OperationResult>("api/v1/iiot/alarms/ack-all", null);
        Message = r.Message;
        await LoadAsync();
    });
}

public sealed partial class RemoteMachineGroup : ObservableObject
{
    public string Machine { get; init; } = "";
    public ObservableCollection<RemoteCommandDto> Commands { get; } = [];
}

public sealed partial class RemoteViewModel : PageViewModel
{
    public override string Title => "کنترل از راه دور تجهیزات";
    public ObservableCollection<RemoteMachineGroup> Groups { get; } = [];
    public ObservableCollection<CommandExecutionDto> Log { get; } = [];
    [ObservableProperty] private CommandExecutionDto? _selectedLog;
    [ObservableProperty] private string? _reason;
    [ObservableProperty] private string? _value;
    [ObservableProperty] private RemoteCommandDto? _pending;
    private readonly List<IDisposable> _subs = [];
    public bool CanApprove => Session.Can(Permissions.RemoteControl.Approve);

    public override async Task OnShownAsync()
    {
        await LoadAsync();
        if (Session.Api.Hub is { } hub)
            _subs.Add(hub.On<CommandStatusDto>(LiveHub.CommandStatus, _ => Dispatcher.UIThread.Post(async () => await LoadLogAsync())));
    }

    public override void OnHidden()
    {
        foreach (var s in _subs) s.Dispose();
    }

    [RelayCommand]
    private Task LoadAsync() => RunAsync(async () =>
    {
        Groups.Clear();
        foreach (var g in (await Session.Api.GetRemoteCommandsAsync()).GroupBy(c => c.MachineName ?? c.Device))
        {
            var group = new RemoteMachineGroup { Machine = g.Key };
            foreach (var c in g) group.Commands.Add(c);
            Groups.Add(group);
        }
        await LoadLogAsync();
    });

    private async Task LoadLogAsync()
    {
        Log.Clear();
        foreach (var e in await Session.Api.GetCommandLogAsync()) Log.Add(e);
    }

    /// <summary>مرحله اول: انتخاب فرمان (نمایش پنل تأیید).</summary>
    [RelayCommand]
    private void Prepare(RemoteCommandDto command)
    {
        Pending = command;
        Value = command.DefaultValue;
        Reason = null;
    }

    [RelayCommand]
    private void CancelPending() => Pending = null;

    /// <summary>مرحله دوم: تأیید صریح کاربر و ارسال فرمان.</summary>
    [RelayCommand]
    private Task ConfirmAsync() => Pending is null ? Task.CompletedTask : RunAsync(async () =>
    {
        var r = await Session.Api.ExecuteCommandAsync(new ExecuteCommandRequest(Pending.Id, null, null, Value, Reason));
        Message = r.Status == "PendingApproval" ? "درخواست ثبت شد و در انتظار تأیید نفر دوم است." : $"{r.Command}: {r.StatusTitle} — {r.Result}";
        IsError = r.Status is "Failed" or "Rejected";
        Pending = null;
        await LoadLogAsync();
    });

    [RelayCommand]
    private Task ApproveAsync(bool approve) => SelectedLog is null ? Task.CompletedTask : RunAsync(async () =>
    {
        var r = await Session.Api.ApproveCommandAsync(SelectedLog.Id, approve);
        Message = $"{r.StatusTitle} {r.Result}";
        await LoadLogAsync();
    });
}

/// <summary>ردیف پویا برای جدول‌های عمومی (گزارش‌ها و اطلاعات پایه).</summary>
public sealed class DynamicRow : Dictionary<string, string>
{
    public Guid? Id { get; init; }
}

public sealed partial class ReportsViewModel : PageViewModel
{
    public override string Title => "مرکز گزارش‌ها";
    public ObservableCollection<ReportDefinitionDto> Reports { get; } = [];
    public ObservableCollection<DynamicRow> Rows { get; } = [];
    [ObservableProperty] private ReportDefinitionDto? _selected;
    [ObservableProperty] private ReportResultDto? _result;
    [ObservableProperty] private string? _summary;
    [ObservableProperty] private int _days = 14;
    public event Action? ResultChanged;

    public override Task OnShownAsync() => RunAsync(async () =>
    {
        foreach (var r in await Session.Api.GetReportsAsync()) Reports.Add(r);
        Selected = Reports.FirstOrDefault(r => r.Key == "oee-by-machine") ?? Reports.FirstOrDefault();
    });

    partial void OnSelectedChanged(ReportDefinitionDto? value) => _ = RunReportAsync();

    public ReportRunRequest Request() => new(Selected!.Key, new Dictionary<string, string?>
    {
        ["from"] = DateTime.UtcNow.Date.AddDays(-Days).ToString("O"),
        ["to"] = DateTime.UtcNow.ToString("O"),
        ["days"] = Days.ToString()
    });

    [RelayCommand]
    private Task RunReportAsync() => Selected is null ? Task.CompletedTask : RunAsync(async () =>
    {
        Result = await Session.Api.RunReportAsync(Request());
        Rows.Clear();
        foreach (var r in Result.Rows)
        {
            var row = new DynamicRow();
            foreach (var c in Result.Columns) row[c.Key] = Format(r.GetValueOrDefault(c.Key), c);
            Rows.Add(row);
        }
        Summary = Result.Summary is null ? null : string.Join("   •   ", Result.Summary.Select(kv => $"{kv.Key}: {kv.Value}"));
        ResultChanged?.Invoke();
    });

    public static string Format(object? v, ReportColumnDto? c = null) => v switch
    {
        null => "",
        JsonElement { ValueKind: JsonValueKind.Number } n => c?.Type == "percent" ? Ui.N(n.GetDouble()) + "٪" : Ui.N(n.GetDouble(), 2),
        JsonElement { ValueKind: JsonValueKind.True } => "✓",
        JsonElement { ValueKind: JsonValueKind.False } => "",
        JsonElement { ValueKind: JsonValueKind.Null } => "",
        JsonElement e when e.ValueKind == JsonValueKind.String && DateTime.TryParse(e.GetString(), null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt) && e.GetString()!.Contains('T') => dt.ToShamsiDateTime(),
        JsonElement e => e.ToString(),
        _ => v.ToString() ?? ""
    };
}

public sealed partial class DataViewModel : PageViewModel
{
    public override string Title => "اطلاعات پایه و همه موجودیت‌ها";
    public ObservableCollection<EntityMetadataDto> Entities { get; } = [];
    public ObservableCollection<DynamicRow> Rows { get; } = [];
    [ObservableProperty] private EntityMetadataDto? _selected;
    [ObservableProperty] private string? _search;
    [ObservableProperty] private int _total;
    public event Action? ColumnsChanged;

    public override Task OnShownAsync() => RunAsync(async () =>
    {
        foreach (var e in await Session.Api.GetMetadataAsync()) Entities.Add(e);
        Selected = Entities.FirstOrDefault(e => e.Route == "items") ?? Entities.FirstOrDefault();
    });

    partial void OnSelectedChanged(EntityMetadataDto? value)
    {
        ColumnsChanged?.Invoke();
        _ = LoadAsync();
    }

    [RelayCommand]
    private Task LoadAsync() => Selected is null ? Task.CompletedTask : RunAsync(async () =>
    {
        var page = await Session.Api.QueryEntityAsync(Selected.Route, new QueryRequest { Page = 1, PageSize = 500, Search = Search });
        Total = page.Total;
        Rows.Clear();
        foreach (var item in page.Items)
        {
            var row = new DynamicRow { Id = item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out var g) ? g : null };
            foreach (var p in item.EnumerateObject())
                row[p.Name.ToLowerInvariant()] = ReportsViewModel.Format(p.Value);
            // جایگزینی شناسه ارجاع‌ها و enumها با متن نمایشی
            foreach (var f in Selected.Fields)
            {
                var key = f.Name.ToLowerInvariant();
                if (row.TryGetValue(key + "__text", out var text) && !string.IsNullOrEmpty(text)) row[key] = text;
            }
            Rows.Add(row);
        }
    });
}

public sealed partial class SettingsViewModel : PageViewModel
{
    public override string Title => "تنظیمات و درباره";
    public string Server => Session.Api.BaseUrl;
    public string User => $"{Session.User.FullName} ({Session.User.UserName})";
    public string Roles => string.Join("، ", Session.User.Roles);
    public int PermissionCount => Session.User.Permissions.Count;
    public string Version => typeof(SettingsViewModel).Assembly.GetName().Version?.ToString() ?? "1.0";
}
