using Microsoft.Extensions.DependencyInjection;
using PcCompanion.Core.Commands;

namespace PcCompanion.Lighting;

public static class LightingModule
{
    /// <summary>RGB (OpenRGB SDK). Ayarlar: settings.json → "rgb".</summary>
    public static IServiceCollection AddLightingModule(this IServiceCollection services)
    {
        services.AddSingleton<RgbService>();
        services.AddHostedService(sp => sp.GetRequiredService<RgbService>());
        services.AddSingleton<ICommandHandler, RgbCommandHandler>();
        return services;
    }
}
