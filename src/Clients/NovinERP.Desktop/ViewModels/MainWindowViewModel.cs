using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.AspNetCore.SignalR.Client;
using NovinERP.Contracts;
using NovinERP.Desktop.Services;

namespace NovinERP.Desktop.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase
{
    public ObservableCollection<NavItem> Navigation { get; } = [];
    [ObservableProperty] private NavItem? _selectedNav;
    [ObservableProperty] private PageViewModel? _currentPage;
    [ObservableProperty] private string _clock = "";
    [ObservableProperty] private string _connection = "در حال اتصال...";
    [ObservableProperty] private bool _connected;
    [ObservableProperty] private int _activeAlarms;
    [ObservableProperty] private string? _lastAlarm;

    public string UserName => Session.User.FullName;
    public string Server => Session.Api.BaseUrl;
    private readonly DispatcherTimer _timer;

    public MainWindowViewModel()
    {
        void Add(string title, string icon, Func<PageViewModel> f, string? perm = null)
        {
            if (perm is null || Session.Can(perm)) Navigation.Add(new NavItem(title, icon, f, perm));
        }
        Add("داشبورد", "Icon.SpaceDashboard", () => new DashboardViewModel(), Permissions.Dashboard.View);
        Add("پایش ماشین‌ها", "Icon.PrecisionManufacturing", () => new MachinesViewModel(), Permissions.Production.View);
        Add("دستورات کار", "Icon.Assignment", () => new WorkOrdersViewModel(), Permissions.Production.View);
        Add("ترمینال اپراتور", "Icon.TouchApp", () => new TerminalViewModel(), Permissions.Production.Terminal);
        Add("انبار", "Icon.Warehouse", () => new InventoryViewModel(), Permissions.Inventory.View);
        Add("آلارم‌ها", "Icon.Warning", () => new AlarmsViewModel(), Permissions.IIoT.View);
        Add("کنترل از راه دور", "Icon.SettingsRemote", () => new RemoteViewModel(), Permissions.RemoteControl.View);
        Add("گزارش‌ها", "Icon.Assessment", () => new ReportsViewModel(), Permissions.Reports.View);
        Add("اطلاعات پایه", "Icon.Storage", () => new DataViewModel(), Permissions.MasterData.View);
        Add("تنظیمات", "Icon.Settings", () => new SettingsViewModel());
        SelectedNav = Navigation.FirstOrDefault();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Clock = $"{PersianDate.ToLocal(DateTime.UtcNow):HH:mm:ss}  {DateTime.UtcNow.ToShamsiLong()}";
        _timer.Start();
        _ = ConnectLiveAsync();
    }

    partial void OnSelectedNavChanged(NavItem? value)
    {
        CurrentPage?.OnHidden();
        CurrentPage = value?.Factory();
        if (CurrentPage is not null) _ = CurrentPage.OnShownAsync();
    }

    private async Task ConnectLiveAsync()
    {
        try
        {
            var hub = await Session.Api.ConnectLiveAsync();
            hub.On<AlarmDto>(LiveHub.AlarmRaised, a => Dispatcher.UIThread.Post(() =>
            {
                ActiveAlarms++;
                LastAlarm = $"⚠ {a.Machine}: {a.Message}";
            }));
            hub.Reconnecting += _ => { Dispatcher.UIThread.Post(() => { Connected = false; Connection = "در حال اتصال مجدد..."; }); return Task.CompletedTask; };
            hub.Reconnected += _ => { Dispatcher.UIThread.Post(() => { Connected = true; Connection = "متصل (بلادرنگ)"; }); return Task.CompletedTask; };
            hub.Closed += _ => { Dispatcher.UIThread.Post(() => { Connected = false; Connection = "قطع"; }); return Task.CompletedTask; };
            await hub.InvokeAsync(LiveHub.SubscribeAllTelemetry);
            Connected = true;
            Connection = "متصل (بلادرنگ)";
            ActiveAlarms = (await Session.Api.GetAlarmsAsync()).Count(a => a.State != "Cleared");
        }
        catch (Exception ex)
        {
            Connected = false;
            Connection = "بدون اتصال بلادرنگ: " + ex.Message;
        }
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        var app = Avalonia.Application.Current!;
        var dark = app.ActualThemeVariant != Avalonia.Styling.ThemeVariant.Dark;
        app.RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
        AppSettings.Current.DarkMode = dark;
        AppSettings.Current.Save();
    }

    [RelayCommand]
    private void GoAlarms() => SelectedNav = Navigation.FirstOrDefault(n => n.Title == "آلارم‌ها");
}
