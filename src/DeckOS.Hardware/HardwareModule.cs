using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using DeckOS.Core.Commands;
using DeckOS.Core.Hardware;
using DeckOS.Hardware.Fans;
using DeckOS.Hardware.Sensors;

namespace DeckOS.Hardware;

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
