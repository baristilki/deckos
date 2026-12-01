using Microsoft.Extensions.DependencyInjection;
using PcCompanion.Core.Commands;

namespace PcCompanion.Shortcuts;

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
        return services;
    }
}
