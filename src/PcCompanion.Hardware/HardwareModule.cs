using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PcCompanion.Hardware.Sensors;

namespace PcCompanion.Hardware;

public static class HardwareModule
{
    /// <summary>Sensör okuma servisini kaydeder. Ayarlar: "Sensors" bölümü.</summary>
    public static IServiceCollection AddHardwareModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<SensorOptions>(configuration.GetSection("Sensors"));
        services.AddHostedService<SensorService>();
        return services;
    }
}
