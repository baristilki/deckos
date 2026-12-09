using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using DeckOS.Core.Commands;
using DeckOS.Core.Messaging;
using DeckOS.Server.Admin;
using DeckOS.Shortcuts;

namespace DeckOS.Server.Desktop;

/// <summary>"programs" topic'inin öğesi. Kısayolun yolu istemciye gönderilmez; yalnız kimlik.</summary>
public sealed record ProgramInfo(string Id, string Name, string Folder);

/// <summary>
/// Programlar widget'ı: Başlat menüsündeki kurulu programlar (yönetim sayfasındaki "Program aç" listesiyle aynı),
/// ikonları ve tek dokunuşla açma. Liste yalnız bir cihaz widget'ı gösterirken taranır; 10 dakikada bir yenilenir.
/// Kimlik, kısayol yolunun kısa özeti: tablet yol görmez, yalnız bu listedeki programları açtırabilir.
/// </summary>
public sealed class ProgramsService(
    IEventBus bus,
    ITopicWatchers watchers,
    ShellLauncher launcher,
    ILogger<ProgramsService> logger) : BackgroundService
{
    public const string Topic = "programs";

    private static readonly TimeSpan Rescan = TimeSpan.FromMinutes(10);

    private volatile Dictionary<string, string> _paths = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte[]?> _icons = new(StringComparer.Ordinal);
    private DateTime _scanned = DateTime.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (watchers.HasSubscriber(Topic) && DateTime.UtcNow - _scanned > Rescan)
            {
                try
                {
                    Scan();
                }
                catch (Exception ex)
                {
                    logger.LogWarning("Programlar taranamadı: {Message}", ex.Message);
                }

                _scanned = DateTime.UtcNow;
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void Scan()
    {
        var apps = AppPicker.InstalledApps().Where(AppPicker.IsProgram).ToList();
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        var list = new List<ProgramInfo>(apps.Count);
        foreach (var app in apps)
        {
            var id = IdOf(app.Path);
            if (paths.TryAdd(id, app.Path))
            {
                list.Add(new ProgramInfo(id, app.Name, app.Folder));
            }
        }

        var changed = list.Count != _paths.Count || list.Any(p => !_paths.ContainsKey(p.Id));
        _paths = paths;
        bus.PublishState(Topic, list.ToArray());
        if (changed)
        {
            logger.LogInformation("Programlar: {Count} kurulu program", list.Count);
        }
    }

    public void Launch(string id)
    {
        if (!_paths.TryGetValue(id, out var path))
        {
            throw new KeyNotFoundException($"Program yok: {id}");
        }

        logger.LogInformation("Program açılıyor: {Name}", Path.GetFileNameWithoutExtension(path));
        launcher.Open(path);
    }

    public byte[]? Icon(string id) =>
        _paths.TryGetValue(id, out var path) ? _icons.GetOrAdd(path, AppPicker.Icon) : null;

    private static string IdOf(string path) =>
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..12].ToLowerInvariant();
}

/// <summary>program.launch {id}</summary>
public sealed class ProgramCommandHandler(ProgramsService programs) : ICommandHandler
{
    public string Prefix => "program.";

    public ValueTask<CommandResult> HandleAsync(CommandRequest request, CancellationToken cancellationToken)
    {
        if (request.Action != "program.launch"
            || request.Args.ValueKind != System.Text.Json.JsonValueKind.Object
            || !request.Args.TryGetProperty("id", out var id)
            || id.ValueKind != System.Text.Json.JsonValueKind.String)
        {
            return ValueTask.FromResult(CommandResult.Fail("bad_args", "program.launch {id} bekleniyor."));
        }

        try
        {
            programs.Launch(id.GetString()!);
            return ValueTask.FromResult(CommandResult.Success());
        }
        catch (KeyNotFoundException ex)
        {
            return ValueTask.FromResult(CommandResult.Fail("not_found", ex.Message));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            return ValueTask.FromResult(CommandResult.Fail("failed", ex.Message));
        }
    }
}

public static class ProgramEndpoints
{
    /// <summary>GET /api/programs/icon/{id} — listedeki programın ikonu (64 px PNG).</summary>
    public static IEndpointRouteBuilder MapProgramEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/programs/icon/{id}", (string id, ProgramsService programs, HttpContext context) =>
        {
            if (programs.Icon(id) is not { } png)
            {
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = "public, max-age=86400";
            return Results.Bytes(png, "image/png");
        });
        return app;
    }
}
