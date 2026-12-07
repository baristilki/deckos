using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using DeckOS.Core.Commands;
using DeckOS.Core.Messaging;
using DeckOS.Core.Settings;

namespace DeckOS.Shortcuts;

/// <summary>settings.json → "games".</summary>
public sealed class GameOptions
{
    /// <summary>Kurulu Steam oyunlarını otomatik listele.</summary>
    public bool Steam { get; set; } = true;

    /// <summary>Kurulu Riot oyunlarını (League of Legends, Valorant, TFT) otomatik listele.</summary>
    public bool Riot { get; set; } = true;

    /// <summary>Listede gösterilmeyecek oyunlar (kimlik ya da adın bir parçası).</summary>
    public List<string> Hidden { get; set; } = [];

    /// <summary>Elle eklenen oyunlar/programlar.</summary>
    public List<CustomGame> Custom { get; set; } = [];

    /// <summary>Oyun kimliği → ayar ekranından yüklenen afiş ("/icons/..."). Bulunan afişin yerine geçer.</summary>
    public Dictionary<string, string> Images { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <param name="Image">Afiş: ayar ekranından yüklenen resim ("/icons/..."), isteğe bağlı.</param>
public sealed class CustomGame
{
    public string Name { get; set; } = "";

    public string Target { get; set; } = "";

    public string? Args { get; set; }

    public string? Image { get; set; }
}

/// <summary>"games" topic'inin öğesi. Hedef yollar istemciye gönderilmez; yalnız kimlik.</summary>
/// <param name="Cover">Afiş adresi (sunucuya göre) ya da null.</param>
/// <param name="Icon">Afiş yoksa kutunun ortasında gösterilecek oyun ikonu (PNG) ya da null.</param>
public sealed record GameInfo(string Id, string Name, string Source, string? Cover, string? Icon = null);

/// <summary>
/// Kurulu oyunları bulur ve tek dokunuşla başlatır.
///  - Steam: libraryfolders.vdf → her kütüphanedeki appmanifest_*.acf. Afişler Steam'in yerel önbelleğinden
///    (appcache\librarycache\&lt;appid&gt;\...\library_600x900.jpg) — internet gerekmez. Başlatma: steam://rungameid/&lt;appid&gt;.
///  - Riot: Riot Client kuruluysa bilinen ürün klasörleri; başlatma RiotClientServices --launch-product.
///  - Elle eklenenler: settings.json → games.custom.
/// 5 dakikada bir ve ayar değişince yeniden taranır.
/// </summary>
public sealed partial class GameService(
    IEventBus bus,
    ISettingsStore settings,
    ShellLauncher launcher,
    ILogger<GameService> logger) : BackgroundService
{
    public const string Topic = "games";

    private static readonly string[] CoverNames =
        ["library_600x900.jpg", "library_capsule.jpg", "library_600x900_2x.jpg", "library_header.jpg", "header.jpg"];

    // Oyun olmayan Steam kayıtları.
    private static readonly HashSet<string> SteamTools = new(StringComparer.Ordinal) { "228980", "250820", "1070560", "1391110", "1493710", "1628350" };

    // Meta: Riot Client'ın ProgramData\Riot Games\Metadata\<meta>.live klasörü (oyunun ikonu orada).
    private static readonly (string Folder, string Product, string Name, string Meta)[] RiotProducts =
    [
        ("League of Legends", "league_of_legends", "League of Legends", "league_of_legends"),
        ("VALORANT", "valorant", "VALORANT", "valorant"),
        ("Teamfight Tactics", "league_of_legends", "Teamfight Tactics", "teamfighttactics"),
    ];

    private volatile Dictionary<string, Entry> _games = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _rescan = new(0, 1);

    private sealed record Entry(GameInfo Info, string Target, string? Args, string? CoverPath, string? IconPath = null);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        settings.Changed += (_, _) =>
        {
            try { _rescan.Release(); } catch (SemaphoreFullException) { }
        };

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                Scan();
            }
            catch (Exception ex)
            {
                logger.LogWarning("Oyunlar taranamadı: {Message}", ex.Message);
            }

            try
            {
                await _rescan.WaitAsync(TimeSpan.FromMinutes(5), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    public void Launch(string id)
    {
        if (!_games.TryGetValue(id, out var game))
        {
            throw new KeyNotFoundException($"Oyun yok: {id}");
        }

        logger.LogInformation("Oyun başlatılıyor: {Name}", game.Info.Name);
        launcher.Open(game.Target, game.Args);
    }

    public string? CoverPath(string id) => _games.TryGetValue(id, out var game) ? game.CoverPath : null;

    public string? IconPath(string id) => _games.TryGetValue(id, out var game) ? game.IconPath : null;
    private void Scan()
    {
        var options = settings.Get<GameOptions>("games");
        var found = new List<Entry>();
        if (options.Steam)
        {
            found.AddRange(ScanSteam());
        }

        if (options.Riot)
        {
            found.AddRange(ScanRiot());
        }

        var n = 0;
        foreach (var custom in options.Custom)
        {
            if (string.IsNullOrWhiteSpace(custom.Name) || string.IsNullOrWhiteSpace(custom.Target))
            {
                continue;
            }

            var cover = custom.Image is { Length: > 0 } image && image.StartsWith("/icons/", StringComparison.Ordinal) ? image : null;
            found.Add(new Entry(new GameInfo($"custom-{++n}", custom.Name.Trim(), "custom", cover),
                Environment.ExpandEnvironmentVariables(custom.Target), custom.Args, null));
        }

        // Kullanıcının seçtiği afiş, bulunanın yerine geçer.
        for (var i = 0; i < found.Count; i++)
        {
            if (options.Images.TryGetValue(found[i].Info.Id, out var own) && own.StartsWith("/icons/", StringComparison.Ordinal))
            {
                found[i] = found[i] with { Info = found[i].Info with { Cover = own } };
            }
        }

        var visible = found
            .Where(e => !options.Hidden.Any(h => h.Length > 0
                && (e.Info.Id.Equals(h, StringComparison.OrdinalIgnoreCase) || e.Info.Name.Contains(h, StringComparison.OrdinalIgnoreCase))))
            .OrderBy(e => e.Info.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var changed = visible.Count != _games.Count || visible.Any(e => !_games.ContainsKey(e.Info.Id));
        var imagesChanged = visible.Any(e => _games.TryGetValue(e.Info.Id, out var old) && old.Info != e.Info);
        _games = visible.ToDictionary(e => e.Info.Id, StringComparer.OrdinalIgnoreCase);
        bus.PublishState(Topic, visible.Select(e => e.Info).ToArray());
        if (changed || imagesChanged)
        {
            logger.LogInformation("Oyunlar: {Count} ({Names})", visible.Count, string.Join(", ", visible.Select(e => e.Info.Name)));
        }
    }

    private static IEnumerable<Entry> ScanSteam()
    {
        var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
                    ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
        if (string.IsNullOrEmpty(steam) || !Directory.Exists(steam))
        {
            yield break;
        }

        steam = Path.GetFullPath(steam);
        var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steam };
        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
        {
            foreach (Match m in VdfPath().Matches(File.ReadAllText(vdf)))
            {
                libraries.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
            }
        }

        var cache = Path.Combine(steam, "appcache", "librarycache");
        foreach (var library in libraries)
        {
            var apps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(apps))
            {
                continue;
            }

            foreach (var manifest in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                string text;
                try
                {
                    text = File.ReadAllText(manifest);
                }
                catch (IOException)
                {
                    continue;
                }

                var id = VdfValue("appid").Match(text).Groups[1].Value;
                var name = VdfValue("name").Match(text).Groups[1].Value;
                if (id.Length == 0 || name.Length == 0 || SteamTools.Contains(id)
                    || name.Contains("Redistributable", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("Proton", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var key = "steam-" + id;
                var cover = FindCover(Path.Combine(cache, id));
                yield return new Entry(
                    new GameInfo(key, name, "steam", cover is null ? null : $"/api/games/cover/{key}?v={File.GetLastWriteTimeUtc(cover).Ticks % 1000000}"),
                    "steam://rungameid/" + id, null, cover);
            }
        }
    }

    private static string? FindCover(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return null;
        }

        try
        {
            var files = Directory.EnumerateFiles(folder, "*.jpg", SearchOption.AllDirectories).ToList();
            foreach (var name in CoverNames)
            {
                var hit = files.FirstOrDefault(f => Path.GetFileName(f).Equals(name, StringComparison.OrdinalIgnoreCase));
                if (hit is not null)
                {
                    return hit;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    private static IEnumerable<Entry> ScanRiot()
    {
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
        {
            var root = Path.Combine(drive.Name, "Riot Games");
            var client = Path.Combine(root, "Riot Client", "RiotClientServices.exe");
            if (!File.Exists(client))
            {
                continue;
            }

            var metadata = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Riot Games", "Metadata");
            foreach (var (folder, product, name, meta) in RiotProducts)
            {
                if (Directory.Exists(Path.Combine(root, folder)))
                {
                    var id = "riot-" + folder.ToLowerInvariant().Replace(' ', '-');
                    string? ico = Path.Combine(metadata, meta + ".live", meta + ".live.ico");
                    if (!File.Exists(ico))
                    {
                        ico = null;
                    }

                    yield return new Entry(
                        new GameInfo(id, name, "riot", null, ico is null ? null : $"/api/games/icon/{id}?v={File.GetLastWriteTimeUtc(ico).Ticks % 1000000}"),
                        client, $"--launch-product={product} --launch-patchline=live", null, ico);
                }
            }

            yield break;
        }
    }

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"")]
    private static partial Regex VdfPath();

    private static Regex VdfValue(string key) => new("\"" + key + "\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
}

/// <summary>game.launch {id}</summary>
public sealed class GameCommandHandler(GameService games) : ICommandHandler
{
    public string Prefix => "game.";

    public ValueTask<CommandResult> HandleAsync(CommandRequest request, CancellationToken cancellationToken)
    {
        if (request.Action != "game.launch"
            || request.Args.ValueKind != System.Text.Json.JsonValueKind.Object
            || !request.Args.TryGetProperty("id", out var id)
            || id.ValueKind != System.Text.Json.JsonValueKind.String)
        {
            return ValueTask.FromResult(CommandResult.Fail("bad_args", "game.launch {id} bekleniyor."));
        }

        try
        {
            games.Launch(id.GetString()!);
            return ValueTask.FromResult(CommandResult.Success());
        }
        catch (KeyNotFoundException ex)
        {
            return ValueTask.FromResult(CommandResult.Fail("not_found", ex.Message));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return ValueTask.FromResult(CommandResult.Fail("failed", ex.Message));
        }
    }
}

public static class GameEndpoints
{
    /// <summary>GET /api/games/cover/{id} — Steam önbelleğindeki afiş (yalnız bilinen oyunların dosyası sunulur).</summary>
    public static IEndpointRouteBuilder MapGameEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/games/cover/{id}", (string id, GameService games, HttpContext context) =>
        {
            if (games.CoverPath(id) is not { } path || !File.Exists(path))
            {
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = "public, max-age=604800";
            return Results.File(path, "image/jpeg");
        });
        app.MapGet("/api/games/icon/{id}", (string id, GameService games, HttpContext context) =>
        {
            if (games.IconPath(id) is not { } path || IcoPng.FromFile(path) is not { } png)
            {
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = "public, max-age=604800";
            return Results.Bytes(png, "image/png");
        });
        return app;
    }
}
