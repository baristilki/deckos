using System.Text.Json;
using PcCompanion.Core.Messaging;
using PcCompanion.Server.Config;

namespace PcCompanion.Server.Layout;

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
        _logger.LogInformation("Düzen yayınlandı: {Pages} sayfa, {Widgets} widget",
            root.GetProperty("pages").GetArrayLength(), CountWidgets(root));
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
