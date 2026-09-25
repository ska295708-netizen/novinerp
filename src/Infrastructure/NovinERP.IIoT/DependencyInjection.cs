using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NovinERP.Application.Abstractions;
using NovinERP.Application.Dashboard;
using NovinERP.IIoT.Runtime;

namespace NovinERP.IIoT;

public static class DependencyInjection
{
    /// <summary>ثبت ماژول اینترنت اشیای صنعتی: درایورها، مدیر دستگاه، پردازش تله‌متری و Historian.</summary>
    public static IServiceCollection AddIIoT(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<IIoTOptions>(config.GetSection("IIoT"));
        services.AddHttpClient("iiot", c => c.Timeout = TimeSpan.FromSeconds(10));
        services.AddSingleton<TelemetryChannel>();
        services.AddSingleton<LiveTagCache>();
        services.AddSingleton<ILiveTagCache>(sp => sp.GetRequiredService<LiveTagCache>());
        services.AddSingleton<DeviceManager>();
        services.AddSingleton<IDeviceGateway>(sp => sp.GetRequiredService<DeviceManager>());
        services.AddSingleton<ITelemetryIngestion>(sp => sp.GetRequiredService<DeviceManager>());
        services.AddHostedService(sp => sp.GetRequiredService<DeviceManager>());
        services.AddHostedService<TelemetryProcessor>();
        services.AddHostedService<TelemetryRetentionJob>();
        return services;
    }
}
