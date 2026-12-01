using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PcCompanion.Core.Commands;
using PcCompanion.Core.Hardware;
using PcCompanion.Hardware.Fans;
using PcCompanion.Hardware.Sensors;

namespace PcCompanion.Hardware;

public static class HardwareModule
{
    /// <summary>Sensör okuma ve fan kontrolü. Ayarlar: appsettings "Sensors", settings.json "fans".</summary>
    public static IServiceCollection AddHardwareModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<SensorOptions>(configuration.GetSection("Sensors"));
        services.AddSingleton<FanService>();
        services.AddSingleton<ICommandHandler, FanCommandHandler>();
        services.AddSingleton<LianLi.LianLiFanService>();
        services.AddHostedService(sp => sp.GetRequiredService<LianLi.LianLiFanService>());
        services.AddSingleton<Core.Lighting.IExternalLights>(sp => sp.GetRequiredService<LianLi.LianLiFanService>());
        services.AddSingleton<SensorService>();
        services.AddSingleton<IHardwareReady>(sp => sp.GetRequiredService<SensorService>());
        services.AddHostedService(sp => sp.GetRequiredService<SensorService>());
        return services;
    }
}
