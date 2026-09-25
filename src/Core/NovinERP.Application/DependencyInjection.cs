using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NovinERP.Application.Common;
using NovinERP.Application.Dashboard;
using NovinERP.Application.Data;
using NovinERP.Application.IIoT;
using NovinERP.Application.Inventory;
using NovinERP.Application.Maintenance;
using NovinERP.Application.Planning;
using NovinERP.Application.Platform;
using NovinERP.Application.Production;
using NovinERP.Application.Quality;
using NovinERP.Application.Reports;

namespace NovinERP.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddSingleton<EntityRegistry>();
        services.TryAddSingleton<ILiveTagCache, NullLiveTagCache>();

        services.AddScoped<NumberingService>();
        services.AddScoped<NotificationService>();
        services.AddScoped<InventoryService>();
        services.AddScoped<TraceabilityService>();
        services.AddScoped<WorkOrderService>();
        services.AddScoped<OeeService>();
        services.AddScoped<MrpService>();
        services.AddScoped<SchedulingService>();
        services.AddScoped<QualityService>();
        services.AddScoped<MaintenanceService>();
        services.AddScoped<AlarmService>();
        services.AddScoped<RemoteControlService>();
        services.AddScoped<MachineMonitorService>();
        services.AddScoped<DashboardService>();
        services.AddScoped<EntityCrudService>();
        services.AddScoped<DataTransferService>();
        services.AddScoped<SearchService>();
        services.AddScoped<ReportService>();
        services.AddScoped<Finance.LedgerService>();
        services.AddScoped<Finance.FinanceSetupService>();
        services.AddScoped<Finance.InvoiceService>();
        services.AddScoped<Finance.PaymentService>();
        services.AddScoped<Finance.InventoryPostingService>();
        services.AddScoped<Finance.FinanceQueryService>();

        // ثبت خودکار همه گزارش‌ها
        foreach (var type in typeof(IReport).Assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IReport).IsAssignableFrom(t)))
            services.AddScoped(typeof(IReport), type);

        return services;
    }
}
