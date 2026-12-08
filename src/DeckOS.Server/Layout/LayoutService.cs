using System.Text.Json;
using DeckOS.Core.Messaging;
using DeckOS.Server.Config;

namespace DeckOS.Server.Layout;

/// <summary>
/// config/layout.json dosyasını "layout" topic'ine yayınlar ve dosya değişince tüm istemcilere
/// yeniden gönderir. Dosya yoksa layout.default.json'dan kopyalanır.
/// Geçersiz bir kayıtta son geçerli düzen yayında kalır.
/// </summary>
public sealed class LayoutService : IHostedService, IDisposable
{
    public const string Topic = "layout";

    private readonly IEventBus _bus;
    private readonly ILogger<LayoutService> _logger;
    private readonly JsonFileWatcher _file;

    /// <summary>"Bu program açılınca bu sayfaya geç" kuralları (sayfa sırasıyla): sayfa kimliği → işlem adları.</summary>
    public IReadOnlyList<(string PageId, string[] Apps)> AutoPages { get; private set; } = [];

    public LayoutService(IEventBus bus, AppPaths paths, ILogger<LayoutService> logger)
    {
        _bus = bus;
        _logger = logger;
        _file = new JsonFileWatcher(paths.ConfigDir, "layout.json", "layout.default.json", logger,
            Publish, () => bus.PublishState(Topic, EmptyLayout()));
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _file.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Dispose() => _file.Dispose();

    private void Publish(JsonElement root)
    {
        if (Validate(root) is { } problem)
        {
            _logger.LogWarning("Düzen geçersiz, önceki düzen korunuyor: {Problem}", problem);
            return;
        }

        _bus.PublishState(Topic, root);
        AutoPages = ReadAutoPages(root);
        _logger.LogInformation("Düzen yayınlandı: {Pages} sayfa, {Widgets} widget",
            root.GetProperty("pages").GetArrayLength(), CountWidgets(root));
    }

    /// <summary>pages[].autoApps: ["League of Legends", "cs2.exe"] → küçük harf, .exe'siz. Gizli sayfalar atlanır.</summary>
    private static List<(string, string[])> ReadAutoPages(JsonElement root)
    {
        var list = new List<(string, string[])>();
        var index = 0;
        foreach (var page in root.GetProperty("pages").EnumerateArray())
        {
            var id = page.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString()! : index.ToString();
            index++;
            if (page.TryGetProperty("hidden", out var hidden) && hidden.ValueKind == JsonValueKind.True)
            {
                continue;
            }

            if (!page.TryGetProperty("autoApps", out var apps) || apps.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var names = apps.EnumerateArray()
                .Where(a => a.ValueKind == JsonValueKind.String)
                .Select(a => NormalizeApp(a.GetString()!))
                .Where(a => a.Length > 0)
                .Distinct()
                .ToArray();
            if (names.Length > 0)
            {
                list.Add((id, names));
            }
        }

        return list;
    }

    public static string NormalizeApp(string name)
    {
        var n = name.Trim().ToLowerInvariant();
        return n.EndsWith(".exe", StringComparison.Ordinal) ? n[..^4] : n;
    }

    /// <summary>İstemcinin çökmeden çizebilmesi için gereken asgari yapı. Hata yoksa null.</summary>
    public static string? Validate(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return "kök bir JSON nesnesi olmalı";
        }

        if (!root.TryGetProperty("grid", out var grid)
            || !TryPositiveInt(grid, "cols", out var cols)
            || !TryPositiveInt(grid, "rows", out var rows))
        {
            return "'grid' içinde pozitif 'cols' ve 'rows' olmalı";
        }

        if (!root.TryGetProperty("pages", out var pages) || pages.ValueKind != JsonValueKind.Array)
        {
            return "'pages' bir dizi olmalı";
        }

        var pageIndex = 0;
        foreach (var page in pages.EnumerateArray())
        {
            pageIndex++;
            if (!page.TryGetProperty("widgets", out var widgets) || widgets.ValueKind != JsonValueKind.Array)
            {
                return $"{pageIndex}. sayfada 'widgets' dizisi yok";
            }

            foreach (var widget in widgets.EnumerateArray())
            {
                var id = widget.TryGetProperty("id", out var idElement) ? idElement.ToString() : "?";
                if (!widget.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
                {
                    return $"widget '{id}': 'type' gerekli";
                }

                if (!TryNonNegativeInt(widget, "x", out var x) || !TryNonNegativeInt(widget, "y", out var y)
                    || !TryPositiveInt(widget, "w", out var w) || !TryPositiveInt(widget, "h", out var h))
                {
                    return $"widget '{id}': x, y, w, h tam sayı olmalı";
                }

                if (x + w > cols || y + h > rows)
                {
                    return $"widget '{id}' ızgaranın ({cols}x{rows}) dışına taşıyor";
                }

                if (widget.TryGetProperty("props", out var props) && props.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null))
                {
                    return $"widget '{id}': 'props' bir nesne olmalı";
                }
            }
        }

        return null;
    }

    private static bool TryPositiveInt(JsonElement obj, string name, out int value) =>
        TryNonNegativeInt(obj, name, out value) && value > 0;

    private static bool TryNonNegativeInt(JsonElement obj, string name, out int value)
    {
        value = 0;
        return obj.ValueKind == JsonValueKind.Object
               && obj.TryGetProperty(name, out var element)
               && element.ValueKind == JsonValueKind.Number
               && element.TryGetInt32(out value)
               && value >= 0;
    }

    private static int CountWidgets(JsonElement root) =>
        root.GetProperty("pages").EnumerateArray().Sum(p => p.GetProperty("widgets").GetArrayLength());

    private static object EmptyLayout() => new
    {
        version = 1,
        grid = new { cols = 6, rows = 4 },
        pages = Array.Empty<object>(),
    };
}
