using Microsoft.Extensions.DependencyInjection;
using PcCompanion.Core.Commands;

namespace PcCompanion.Audio;

public static class AudioModule
{
    public static IServiceCollection AddAudioModule(this IServiceCollection services)
    {
        services.AddSingleton<AudioService>();
        services.AddHostedService(sp => sp.GetRequiredService<AudioService>());
        services.AddSingleton<ICommandHandler, AudioCommandHandler>();
        return services;
    }
}
