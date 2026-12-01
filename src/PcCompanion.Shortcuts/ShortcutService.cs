using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PcCompanion.Core.Messaging;
using PcCompanion.Core.Settings;

namespace PcCompanion.Shortcuts;

/// <summary>"shortcuts" topic'inin öğesi: istemci buton etiket/ikonunu buradan alır (hedef yollar gönderilmez).</summary>
public sealed record ShortcutInfo(string Id, string Name, string? Icon, string Type);

/// <summary>
/// settings.json'daki kısayolları yükler, "shortcuts" topic'ine yayınlar ve çalıştırır.
/// Ayar kaydedilince yeniden yüklenir.
/// </summary>
public sealed class ShortcutService : IHostedService
{
    public const string Topic = "shortcuts";

    private readonly IEventBus _bus;
    private readonly ISettingsStore _settings;
    private readonly ShellLauncher _launcher;
    private readonly ILogger<ShortcutService> _logger;
    private volatile Dictionary<string, ShortcutDefinition> _shortcuts = new(StringComparer.OrdinalIgnoreCase);

    public ShortcutService(IEventBus bus, ISettingsStore settings, ShellLauncher launcher, ILogger<ShortcutService> logger)
    {
        _bus = bus;
        _settings = settings;
        _launcher = launcher;
        _logger = logger;
        settings.Changed += (_, _) => Load();
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        Load();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task RunAsync(string id, CancellationToken ct)
    {
        if (!_shortcuts.TryGetValue(id, out var shortcut))
        {
            throw new KeyNotFoundException($"Kısayol yok: {id}");
        }

        _logger.LogInformation("Kısayol: {Name} ({Type})", shortcut.Name ?? shortcut.Id, shortcut.Type);
        switch (shortcut.Type.ToLowerInvariant())
        {
            case "app":
            case "uri":
            case "url":
                _launcher.Open(Require(shortcut.Target, shortcut), shortcut.Args, shortcut.WorkingDir);
                break;
            case "keys":
                await RunKeysAsync(shortcut.Keys, ct);
                break;
            case "text":
                KeySender.TypeText(Require(shortcut.Text, shortcut));
                break;
            default:
                throw new InvalidOperationException($"Bilinmeyen kısayol tipi: {shortcut.Type}");
        }
    }

    /// <summary>"Ctrl+C" ya da ["Ctrl+C", {"delay":100}, {"text":"..."}, ...]</summary>
    private static async Task RunKeysAsync(JsonElement keys, CancellationToken ct)
    {
        if (keys.ValueKind == JsonValueKind.String)
        {
            KeySender.SendCombo(keys.GetString()!);
            return;
        }

        if (keys.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("'keys' bir metin veya dizi olmalı.");
        }

        foreach (var step in keys.EnumerateArray())
        {
            if (step.ValueKind == JsonValueKind.String)
            {
                KeySender.SendCombo(step.GetString()!);
            }
            else if (step.ValueKind == JsonValueKind.Object && step.TryGetProperty("delay", out var delay) && delay.TryGetInt32(out var ms))
            {
                await Task.Delay(Math.Clamp(ms, 0, 10_000), ct);
            }
            else if (step.ValueKind == JsonValueKind.Object && step.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
            {
                KeySender.TypeText(text.GetString()!);
            }
            else
            {
                throw new InvalidOperationException($"Geçersiz makro adımı: {step}");
            }

            // Uygulamaların tuşları yakalaması için adımlar arasında kısa nefes.
            await Task.Delay(30, ct);
        }
    }

    private static string Require(string? value, ShortcutDefinition shortcut) =>
        string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException($"Kısayol '{shortcut.Id}' için hedef tanımlı değil.")
            : Environment.ExpandEnvironmentVariables(value);

    private void Load()
    {
        var list = _settings.Get<List<ShortcutDefinition>>("shortcuts");

        var map = new Dictionary<string, ShortcutDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var shortcut in list)
        {
            if (string.IsNullOrWhiteSpace(shortcut.Id))
            {
                continue;
            }

            if (shortcut.Type.Equals("keys", StringComparison.OrdinalIgnoreCase) && !KeysValid(shortcut))
            {
                continue;
            }

            map[shortcut.Id] = shortcut;
        }

        _shortcuts = map;
        _bus.PublishState(Topic, map.Values
            .Select(s => new ShortcutInfo(s.Id, s.Name ?? s.Id, s.Icon, s.Type.ToLowerInvariant()))
            .ToArray());
        _logger.LogInformation("{Count} kısayol yüklendi", map.Count);
    }

    /// <summary>Tuş adları ayar yüklenirken doğrulanır: hata kullanıcı butona basınca değil hemen log'a düşer.</summary>
    private bool KeysValid(ShortcutDefinition shortcut)
    {
        try
        {
            var steps = shortcut.Keys.ValueKind == JsonValueKind.String
                ? [shortcut.Keys.GetString()!]
                : shortcut.Keys.ValueKind == JsonValueKind.Array
                    ? shortcut.Keys.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToArray()
                    : throw new FormatException("'keys' tanımlı değil");
            foreach (var step in steps)
            {
                KeySender.Parse(step);
            }

            return true;
        }
        catch (FormatException ex)
        {
            _logger.LogWarning("Kısayol '{Id}' atlandı: {Message}", shortcut.Id, ex.Message);
            return false;
        }
    }

}
