using System.Collections.Concurrent;
using System.Text.Json;

namespace PcCompanion.Server.Diagnostics;

/// <summary>
/// POST /api/client-log — tabletteki panelin JS hatalarını ve bağlantı sorunlarını sunucu loguna yazar.
/// Tabletin ekranı görülemediği için teşhisin tek yolu bu. WebSocket kurulamasa bile çalışsın diye düz HTTP.
/// Kötüye kullanıma karşı: gövde en fazla 4 KB, IP başına dakikada 30 kayıt.
/// </summary>
public static class ClientLogEndpoint
{
    private const int MaxBytes = 4096;
    private const int PerMinute = 30;
    private static readonly ConcurrentDictionary<string, (long Minute, int Count)> Rates = new();

    public static IEndpointRouteBuilder MapClientLog(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/client-log", async (HttpContext context, ILoggerFactory loggers) =>
        {
            var ip = context.Connection.RemoteIpAddress?.ToString() ?? "?";
            if (!Allow(ip))
            {
                return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            }

            var buffer = new byte[MaxBytes];
            var read = 0;
            int n;
            while (read < MaxBytes && (n = await context.Request.Body.ReadAsync(buffer.AsMemory(read))) > 0)
            {
                read += n;
            }

            string level = "info", message = "", agent = "";
            try
            {
                using var doc = JsonDocument.Parse(buffer.AsMemory(0, read));
                var root = doc.RootElement;
                level = Text(root, "level") ?? "info";
                message = Text(root, "message") ?? "";
                agent = Text(root, "ua") ?? "";
            }
            catch (JsonException)
            {
                message = "(okunamayan kayıt)";
            }

            var logger = loggers.CreateLogger("Istemci");
            var device = Short(agent);
            if (level == "error")
            {
                logger.LogWarning("[{Ip} {Device}] {Message}", ip, device, Clip(message));
            }
            else
            {
                logger.LogInformation("[{Ip} {Device}] {Message}", ip, device, Clip(message));
            }

            return Results.NoContent();
        });
        return app;
    }

    private static bool Allow(string ip)
    {
        var minute = Environment.TickCount64 / 60000;
        var entry = Rates.AddOrUpdate(ip, (minute, 1), (_, e) => e.Minute == minute ? (minute, e.Count + 1) : (minute, 1));
        return entry.Count <= PerMinute;
    }

    private static string? Text(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String
            ? e.GetString()
            : null;

    private static string Clip(string text) =>
        (text.Length > 600 ? text[..600] + "…" : text).Replace('\r', ' ').Replace('\n', ' ');

    /// <summary>"Mozilla/5.0 (iPad; CPU OS 9_3_5 like Mac OS X)..." → "iPad iOS 9_3_5".</summary>
    private static string Short(string ua)
    {
        var os = System.Text.RegularExpressions.Regex.Match(ua, @"OS (\d+[_\d]*)");
        if (ua.Contains("iPad")) return "iPad iOS " + os.Groups[1].Value;
        if (ua.Contains("iPhone")) return "iPhone iOS " + os.Groups[1].Value;
        if (ua.Contains("Android")) return "Android";
        return ua.Length > 40 ? ua[..40] : ua;
    }
}
