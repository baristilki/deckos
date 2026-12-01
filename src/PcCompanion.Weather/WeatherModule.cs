using Microsoft.Extensions.DependencyInjection;

namespace PcCompanion.Weather;

public static class WeatherModule
{
    /// <summary>Hava durumu servisi. Ayarlar: config/settings.json → "weather".</summary>
    public static IServiceCollection AddWeatherModule(this IServiceCollection services)
    {
        services.AddHostedService<WeatherService>();
        return services;
    }
}
