using System.Text.Json;
using PcCompanion.Core.Settings;

namespace PcCompanion.Server.Config;

/// <summary>
/// config/settings.json (yoksa settings.default.json'dan kopyalanır). Kaydedilince yeniden okunur
/// ve modüller <see cref="Changed"/> ile haberdar olur. Faz 5'teki ayar ekranı bu dosyayı düzenleyecek.
/// </summary>
public sealed class SettingsService : ISettingsStore, IHostedService, IDisposable
{
    private static readonly JsonSerializerOptions ReadOptions = new(JsonSerializerDefaults.Web)
    {
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    private readonly ILogger<SettingsService> _logger;
    private readonly JsonFileWatcher _file;

    // Sınıf sarmalayıcı: referans ataması atomik, okuyucular kilitsiz tutarlı bir kopya görür.
    private volatile Snapshot? _snapshot;

    public SettingsService(AppPaths paths, ILogger<SettingsService> logger)
    {
        _logger = logger;
        _file = new JsonFileWatcher(paths.ConfigDir, "settings.json", "settings.default.json", logger, OnLoaded);
    }

    public event EventHandler? Changed;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Senkron ilk okuma: sonra başlayan modüller ayarları hazır bulur.
        _file.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Dispose() => _file.Dispose();

    public T Get<T>(string section) where T : class, new()
    {
        var snapshot = _snapshot;
        if (snapshot is null
            || snapshot.Root.ValueKind != JsonValueKind.Object
            || !TryGetSection(snapshot.Root, section, out var element))
        {
            return new T();
        }

        try
        {
            return element.Deserialize<T>(ReadOptions) ?? new T();
        }
        catch (JsonException ex)
        {
            _logger.LogWarning("settings.json '{Section}' bölümü okunamadı, varsayılanlar kullanılıyor: {Message}",
                section, ex.Message);
            return new T();
        }
    }

    private void OnLoaded(JsonElement root)
    {
        var first = _snapshot is null;
        _snapshot = new Snapshot(root);
        if (!first)
        {
            _logger.LogInformation("Ayarlar yeniden yüklendi");
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Bölüm adı büyük/küçük harf duyarsız.</summary>
    private static bool TryGetSection(JsonElement root, string name, out JsonElement section)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                section = property.Value;
                return true;
            }
        }

        section = default;
        return false;
    }

    private sealed record Snapshot(JsonElement Root);
}
