using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DeckOS.Server.Config;
using DeckOS.Server.Layout;
using DeckOS.Server.Security;

namespace DeckOS.Server.Admin;

/// <summary>
/// PC ayar ekranı (/admin) için HTTP API: düzen, ayarlar, ikonlar, eşleştirilmiş cihazlar.
/// Yalnızca bu PC'den (loopback) erişilir. Tarayıcıdaki kötü niyetli bir sitenin isteklerine karşı:
/// "X-DeckOS: admin" başlığı zorunlu (CORS ön kontrolüne takılır, sunucu izin vermez),
/// Host localhost olmalı (DNS rebinding), Origin varsa aynı sunucu olmalı.
/// Not: USB'deki Android (adb reverse) da loopback'ten gelir; fiziksel olarak takılı cihaz güvenilir sayılır.
/// </summary>
public static partial class AdminEndpoints
{
    public const string HeaderName = "X-DeckOS";
    private const int MaxJsonBytes = 1024 * 1024;
    private const int MaxIconBytes = 512 * 1024;

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        // Türkçe karakterler dosyada okunur kalsın (ı yerine ı).
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly Dictionary<string, string> IconTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/png"] = ".png",
        ["image/jpeg"] = ".jpg",
        ["image/svg+xml"] = ".svg",
        ["image/gif"] = ".gif",
    };

    public static IEndpointRouteBuilder MapAdmin(this IEndpointRouteBuilder app)
    {
        // Yüklenen ikonlar herkese açık: tabletler butonlarda gösterir. Adı içerik özeti, değişmez.
        app.MapGet("/icons/{name}", (string name, AppPaths paths, HttpContext context) =>
        {
            if (!IconName().IsMatch(name))
            {
                return Results.NotFound();
            }

            var path = Path.Combine(IconDir(paths), name);
            if (!File.Exists(path))
            {
                return Results.NotFound();
            }

            var headers = context.Response.Headers;
            headers.CacheControl = "public, max-age=31536000, immutable";
            headers.XContentTypeOptions = "nosniff";
            // SVG doğrudan açılırsa içindeki betik çalışmasın.
            headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
            return Results.File(path, ContentTypeOf(name));
        });

        var admin = app.MapGroup("/api/admin").AddEndpointFilter(LocalOnly);

        admin.MapGet("/layout", (AppPaths paths) => ReadJsonFile(Path.Combine(paths.ConfigDir, "layout.json")));

        admin.MapPut("/layout", async (HttpContext context, AppPaths paths, ILoggerFactory loggers) =>
        {
            var node = await ReadBodyAsync(context);
            if (node is not JsonObject)
            {
                return Problem("Düzen bir JSON nesnesi olmalı");
            }

            using (var doc = JsonDocument.Parse(node.ToJsonString()))
            {
                if (LayoutService.Validate(doc.RootElement) is { } problem)
                {
                    return Problem(problem);
                }
            }

            WriteJsonFile(Path.Combine(paths.ConfigDir, "layout.json"), node);
            loggers.CreateLogger("Admin").LogInformation("Düzen ayar ekranından kaydedildi");
            return Results.Json(new { ok = true });
        });

        // Eski settings.json'da olmayan bölüm/alanlar varsayılandan tamamlanır: ayar ekranında hepsi görünsün.
        admin.MapGet("/settings", (AppPaths paths) =>
        {
            var path = Path.Combine(paths.ConfigDir, "settings.json");
            if (!File.Exists(path))
            {
                return Results.NotFound();
            }

            try
            {
                var user = JsonNode.Parse(File.ReadAllText(path), documentOptions: JsonFileWatcher.ParseOptions) as JsonObject ?? [];
                var defaultsPath = Path.Combine(paths.ConfigDir, "settings.default.json");
                if (File.Exists(defaultsPath)
                    && JsonNode.Parse(File.ReadAllText(defaultsPath), documentOptions: JsonFileWatcher.ParseOptions) is JsonObject defaults)
                {
                    FillMissing(user, defaults);
                }

                return Results.Text(user.ToJsonString(WriteOptions), "application/json", Encoding.UTF8);
            }
            catch (JsonException ex)
            {
                return Problem($"settings.json bozuk (satır {ex.LineNumber + 1}): {ex.Message}");
            }
        });

        admin.MapPut("/settings", async (HttpContext context, AppPaths paths, ILoggerFactory loggers) =>
        {
            var node = await ReadBodyAsync(context);
            if (node is not JsonObject)
            {
                return Problem("Ayarlar bir JSON nesnesi olmalı");
            }

            WriteJsonFile(Path.Combine(paths.ConfigDir, "settings.json"), node);
            loggers.CreateLogger("Admin").LogInformation("Ayarlar ayar ekranından kaydedildi");
            return Results.Json(new { ok = true });
        });

        // Yedek: düzen + ayarlar + yüklenen resimler tek dosyada (eşleşmiş cihazlar hariç: onlar bu PC'ye özel).
        admin.MapGet("/backup", (AppPaths paths) =>
        {
            var backup = new JsonObject
            {
                ["deckosBackup"] = 1,
                ["created"] = DateTimeOffset.Now.ToString("O"),
            };
            foreach (var (key, file) in new[] { ("layout", "layout.json"), ("settings", "settings.json") })
            {
                var path = Path.Combine(paths.ConfigDir, file);
                if (File.Exists(path))
                {
                    backup[key] = JsonNode.Parse(File.ReadAllText(path), documentOptions: JsonFileWatcher.ParseOptions);
                }
            }

            var icons = new JsonObject();
            var dir = IconDir(paths);
            if (Directory.Exists(dir))
            {
                foreach (var file in new DirectoryInfo(dir).EnumerateFiles().Where(f => IconName().IsMatch(f.Name)))
                {
                    icons[file.Name] = Convert.ToBase64String(File.ReadAllBytes(file.FullName));
                }
            }

            backup["icons"] = icons;
            return Results.Text(backup.ToJsonString(WriteOptions), "application/json", Encoding.UTF8);
        });

        // Geri yükleme: önce hepsi denetlenir, sonra yazılır. Eski dosyalar .bak olarak kalır.
        admin.MapPost("/restore", async (HttpContext context, AppPaths paths, ILoggerFactory loggers) =>
        {
            var bytes = await ReadBytesAsync(context, 64 * 1024 * 1024);
            JsonObject? backup = null;
            try
            {
                backup = bytes is null ? null : JsonNode.Parse(bytes, documentOptions: JsonFileWatcher.ParseOptions) as JsonObject;
            }
            catch (JsonException)
            {
            }

            if (backup is null || backup["deckosBackup"] is null)
            {
                return Problem("Bu bir DeckOS yedek dosyası değil");
            }

            if (backup["layout"] is not JsonObject layoutNode)
            {
                return Problem("Yedekte düzen yok");
            }

            using (var doc = JsonDocument.Parse(layoutNode.ToJsonString()))
            {
                if (LayoutService.Validate(doc.RootElement) is { } problem)
                {
                    return Problem("Yedekteki düzen geçersiz: " + problem);
                }
            }

            var icons = new List<(string Name, byte[] Data)>();
            if (backup["icons"] is JsonObject iconNodes)
            {
                foreach (var (name, value) in iconNodes)
                {
                    if (!IconName().IsMatch(name) || value?.GetValueKind() != JsonValueKind.String)
                    {
                        continue;
                    }

                    byte[] data;
                    try
                    {
                        data = Convert.FromBase64String(value.GetValue<string>());
                    }
                    catch (FormatException)
                    {
                        continue;
                    }

                    if (data.Length > 2 * 1024 * 1024 || (name.EndsWith(".svg", StringComparison.Ordinal) && UnsafeSvg(Encoding.UTF8.GetString(data))))
                    {
                        continue;
                    }

                    icons.Add((name, data));
                }
            }

            var dir = IconDir(paths);
            Directory.CreateDirectory(dir);
            foreach (var (name, data) in icons)
            {
                File.WriteAllBytes(Path.Combine(dir, name), data);
            }

            if (backup["settings"] is JsonObject settingsNode)
            {
                WriteJsonFile(Path.Combine(paths.ConfigDir, "settings.json"), settingsNode.DeepClone());
            }

            WriteJsonFile(Path.Combine(paths.ConfigDir, "layout.json"), layoutNode.DeepClone());
            loggers.CreateLogger("Admin").LogInformation("Yedek geri yüklendi ({Icons} resim)", icons.Count);
            return Results.Json(new { ok = true, icons = icons.Count, settings = backup["settings"] is JsonObject });
        });

        admin.MapGet("/icons", (AppPaths paths) =>
        {
            var dir = IconDir(paths);
            var list = Directory.Exists(dir)
                ? new DirectoryInfo(dir).EnumerateFiles()
                    .Where(f => IconName().IsMatch(f.Name))
                    .OrderByDescending(f => f.CreationTimeUtc)
                    .Select(f => new { name = f.Name, url = "/icons/" + f.Name, size = f.Length })
                    .ToList<object>()
                : [];
            return Results.Json(list);
        });

        admin.MapPost("/icons", async (HttpContext context, AppPaths paths, ILoggerFactory loggers) =>
        {
            var type = (context.Request.ContentType ?? "").Split(';')[0].Trim();
            if (!IconTypes.TryGetValue(type, out var extension))
            {
                return Problem("Desteklenen biçimler: PNG, JPG, GIF, SVG");
            }

            var bytes = await ReadBytesAsync(context, MaxIconBytes);
            if (bytes is null)
            {
                return Problem($"İkon en fazla {MaxIconBytes / 1024} KB olabilir");
            }

            if (bytes.Length == 0)
            {
                return Problem("Dosya boş");
            }

            if (extension == ".svg" && UnsafeSvg(Encoding.UTF8.GetString(bytes)))
            {
                return Problem("SVG betik veya dış bağlantı içeremez");
            }

            var name = Convert.ToHexString(SHA256.HashData(bytes))[..16].ToLowerInvariant() + extension;
            var dir = IconDir(paths);
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, name);
            if (!File.Exists(path))
            {
                await File.WriteAllBytesAsync(path, bytes);
                loggers.CreateLogger("Admin").LogInformation("İkon yüklendi: {Name} ({Size} bayt)", name, bytes.Length);
            }

            return Results.Json(new { name, url = "/icons/" + name, size = bytes.Length });
        });

        admin.MapDelete("/icons/{name}", (string name, AppPaths paths) =>
        {
            if (!IconName().IsMatch(name))
            {
                return Results.NotFound();
            }

            var path = Path.Combine(IconDir(paths), name);
            if (!File.Exists(path))
            {
                return Results.NotFound();
            }

            File.Delete(path);
            return Results.Json(new { ok = true });
        });

        admin.MapGet("/devices", (DeviceRegistry devices) => Results.Json(devices.List()));

        admin.MapGet("/update", (DeckOS.Server.Desktop.UpdateService updates) => Results.Json(updates.Status, DeckOS.Core.Messaging.ProtocolJson.Options));
        admin.MapPost("/update/check", async (DeckOS.Server.Desktop.UpdateService updates) =>
            Results.Json(await updates.CheckAsync(), DeckOS.Core.Messaging.ProtocolJson.Options));
        admin.MapPost("/update/install", async (DeckOS.Server.Desktop.UpdateService updates) =>
            await updates.InstallAsync() is { } error
                ? Results.Json(new { error }, statusCode: 409)
                : Results.Json(new { ok = true }));

        // Düzgün kapat (konsol penceresi yokken betiklerden): tepsi > Kapat ile aynı.
        admin.MapPost("/shutdown", (IHostApplicationLifetime lifetime) =>
        {
            lifetime.StopApplication();
            return Results.Json(new { ok = true });
        });

        // "Bağlan" sayfası: tablet/telefonun açacağı adresler ve durum.
        admin.MapGet("/info", (ServerInfo info, DeckOS.Server.Desktop.LanInfo lan, DeckOS.Server.Hub.ConnectionManager connections,
            DeckOS.Server.Desktop.TakeoverService takeover) =>
        {
            var (services, apps) = takeover.Counts;
            return Results.Json(new
            {
                version = info.Version,
                elevated = info.Elevated,
                machine = info.Machine,
                port = lan.Port,
                urls = lan.PanelUrls(),
                nameUrl = lan.NameUrl(),
                clients = connections.Count,
                stopped = new { services, apps },
            });
        });

        // Buton → "Program aç": kurulu programlar, ikonları ve Windows'un dosya seçme penceresi.
        // Tasarımcı → sayfa ayarı "Bu program açılınca bu sayfaya geç": şu an pencereli çalışan programlar.
        admin.MapGet("/running", () =>
        {
            var list = new List<(string Name, string Title, string? Path)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var process in System.Diagnostics.Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        if (process.MainWindowHandle == IntPtr.Zero || string.IsNullOrWhiteSpace(process.MainWindowTitle))
                        {
                            continue;
                        }

                        var name = process.ProcessName.ToLowerInvariant();
                        if (!seen.Add(name))
                        {
                            continue;
                        }

                        string? path = null;
                        string? description = null;
                        try
                        {
                            path = process.MainModule?.FileName;
                            description = path is null ? null : System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
                        }
                        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                        {
                        }

                        list.Add((name, string.IsNullOrWhiteSpace(description) ? process.ProcessName : description, path));
                    }
                    catch (InvalidOperationException)
                    {
                        // İşlem bu arada kapandı.
                    }
                }
            }

            return Results.Json(list.OrderBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase)
                .Select(x => new { name = x.Name, title = x.Title, path = x.Path }));
        });

        admin.MapGet("/apps", () => Results.Json(AppPicker.InstalledApps(), DeckOS.Core.Messaging.ProtocolJson.Options));
        admin.MapGet("/apps/icon", (string path, HttpContext context) =>
        {
            if (AppPicker.Icon(path) is not { } png)
            {
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = "private, max-age=3600";
            return Results.Bytes(png, "image/png");
        });
        admin.MapPost("/pick-file", async () => Results.Json(new { path = await AppPicker.PickFileAsync() }));

        admin.MapDelete("/devices/{id}", (string id, DeviceRegistry devices) =>
            devices.Remove(id) ? Results.Json(new { ok = true }) : Results.NotFound());

        return app;
    }

    private static async ValueTask<object?> LocalOnly(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var http = ctx.HttpContext;
        var remote = http.Connection.RemoteIpAddress;
        var local = remote is not null
                    && IPAddress.IsLoopback(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote);
        var host = http.Request.Host.Host;
        var hostOk = host is "localhost" or "127.0.0.1" or "[::1]" or "::1";
        var origin = http.Request.Headers.Origin.ToString();
        var originOk = string.IsNullOrEmpty(origin)
                       || string.Equals(origin, $"{http.Request.Scheme}://{http.Request.Host}", StringComparison.OrdinalIgnoreCase);
        var headerOk = http.Request.Headers[HeaderName] == "admin";

        if (!local || !hostOk)
        {
            return Results.Json(new { error = "Ayar ekranı yalnızca bu bilgisayardan açılabilir (http://localhost:8770/admin/)." },
                statusCode: StatusCodes.Status403Forbidden);
        }

        if (!originOk || !headerOk)
        {
            return Results.Json(new { error = "Geçersiz istek kaynağı" }, statusCode: StatusCodes.Status403Forbidden);
        }

        http.Response.Headers.CacheControl = "no-store";
        return await next(ctx);
    }

    /// <summary>Hedefte olmayan anahtarları kaynaktan kopyalar (nesnelerde iç içe; diziler ve değerler olduğu gibi).</summary>
    private static void FillMissing(JsonObject target, JsonObject source)
    {
        foreach (var (key, value) in source)
        {
            if (!target.ContainsKey(key))
            {
                target[key] = value?.DeepClone();
            }
            else if (target[key] is JsonObject childTarget && value is JsonObject childSource)
            {
                FillMissing(childTarget, childSource);
            }
        }
    }

    private static IResult ReadJsonFile(string path)
    {
        if (!File.Exists(path))
        {
            return Results.NotFound();
        }

        try
        {
            var node = JsonNode.Parse(File.ReadAllText(path), documentOptions: JsonFileWatcher.ParseOptions);
            return Results.Text(node?.ToJsonString(WriteOptions) ?? "null", "application/json", Encoding.UTF8);
        }
        catch (JsonException ex)
        {
            return Problem($"{Path.GetFileName(path)} bozuk (satır {ex.LineNumber + 1}): {ex.Message}");
        }
    }

    /// <summary>Önceki sürümü .bak olarak saklar, sonra atomik yazar (izleyici yarım dosya görmez).</summary>
    private static void WriteJsonFile(string path, JsonNode node)
    {
        if (File.Exists(path))
        {
            File.Copy(path, path + ".bak", overwrite: true);
        }

        var temp = path + ".tmp";
        File.WriteAllText(temp, node.ToJsonString(WriteOptions) + Environment.NewLine, new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }

    private static async Task<JsonNode?> ReadBodyAsync(HttpContext context)
    {
        var bytes = await ReadBytesAsync(context, MaxJsonBytes);
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(bytes, documentOptions: JsonFileWatcher.ParseOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Gövdeyi sınırla okur; sınır aşılırsa null.</summary>
    private static async Task<byte[]?> ReadBytesAsync(HttpContext context, int max)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int n;
        while ((n = await context.Request.Body.ReadAsync(chunk)) > 0)
        {
            if (buffer.Length + n > max)
            {
                return null;
            }

            buffer.Write(chunk, 0, n);
        }

        return buffer.ToArray();
    }

    private static bool UnsafeSvg(string text) =>
        UnsafeSvgPattern().IsMatch(text);

    private static IResult Problem(string message) =>
        Results.Json(new { error = message }, statusCode: StatusCodes.Status400BadRequest);

    private static string IconDir(AppPaths paths) => Path.Combine(paths.ConfigDir, "icons");

    private static string ContentTypeOf(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" => "image/jpeg",
        ".gif" => "image/gif",
        _ => "image/svg+xml",
    };

    [GeneratedRegex(@"^[a-f0-9]{16}\.(png|jpg|gif|svg)$")]
    private static partial Regex IconName();

    [GeneratedRegex(@"<script|<foreignObject|\son\w+\s*=|javascript:|(href|src)\s*=\s*[""']?\s*(https?:|//)",
        RegexOptions.IgnoreCase)]
    private static partial Regex UnsafeSvgPattern();
}
