using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using PcCompanion.Core.Commands;

namespace PcCompanion.Media;

public static class MediaModule
{
    public static IServiceCollection AddMediaModule(this IServiceCollection services)
    {
        services.AddSingleton<MediaService>();
        services.AddHostedService(sp => sp.GetRequiredService<MediaService>());
        services.AddSingleton<ICommandHandler, MediaCommandHandler>();
        return services;
    }

    /// <summary>GET /api/media/cover — o an çalan şarkının kapağı. Adres ?v=özet içerdiği için uzun önbelleklenebilir.</summary>
    public static IEndpointRouteBuilder MapMediaEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/media/cover", (MediaService media, HttpContext context) =>
        {
            if (media.Cover is not { } cover)
            {
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = "public, max-age=86400";
            return Results.Bytes(cover.Bytes, cover.ContentType);
        });
        return app;
    }
}
