using Microsoft.Extensions.DependencyInjection;
using DeckOS.Core.Commands;

namespace DeckOS.Audio;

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
