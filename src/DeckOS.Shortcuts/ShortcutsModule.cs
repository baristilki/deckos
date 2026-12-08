using Microsoft.Extensions.DependencyInjection;
using DeckOS.Core.Commands;

namespace DeckOS.Shortcuts;

public static class ShortcutsModule
{
    /// <summary>Kısayollar ve Discord. Ayarlar: settings.json → "shortcuts", "discord".</summary>
    public static IServiceCollection AddShortcutsModule(this IServiceCollection services)
    {
        services.AddSingleton<ShellLauncher>();
        services.AddSingleton<ShortcutService>();
        services.AddHostedService(sp => sp.GetRequiredService<ShortcutService>());
        services.AddSingleton<DiscordService>();
        services.AddHostedService(sp => sp.GetRequiredService<DiscordService>());
        services.AddSingleton<ICommandHandler, ShortcutCommandHandler>();
        services.AddSingleton<ICommandHandler, DiscordCommandHandler>();
        services.AddSingleton<GameService>();
        services.AddHostedService(sp => sp.GetRequiredService<GameService>());
        services.AddSingleton<ICommandHandler, GameCommandHandler>();
        services.AddSingleton<ObsService>();
        services.AddHostedService(sp => sp.GetRequiredService<ObsService>());
        services.AddSingleton<ICommandHandler, ObsCommandHandler>();
        return services;
    }
}
