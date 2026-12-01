using Microsoft.Extensions.DependencyInjection;

namespace PcCompanion.AiQuota;

public static class AiQuotaModule
{
    /// <summary>Claude Code / Codex kullanım takibi. Ayarlar: settings.json → "ai".</summary>
    public static IServiceCollection AddAiQuotaModule(this IServiceCollection services)
    {
        services.AddHostedService<AiQuotaService>();
        return services;
    }
}
