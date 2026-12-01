using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PcCompanion.Core.Messaging;
using PcCompanion.Core.Settings;

namespace PcCompanion.Shortcuts;

/// <summary>"discord" topic'i. Mode = "hotkey": durum Discord'dan okunmaz, gönderilen kısayollardan izlenir.</summary>
public sealed record DiscordSnapshot(bool Muted, bool Deafened, string Mode);

/// <summary>
/// Discord sessiz/sağır: Discord'un genel (oyun içindeyken de çalışan) tuş atamalarına kısayol gönderir.
/// Discord'un kendi durumunu okuyamaz (bunun için Discord RPC onayı gerekir); bu yüzden durum
/// gönderilen tuşlardan takip edilir. Discord'da elle değiştirilirse "discord.reset" ile eşitlenir.
/// Discord davranışı: sağırlaştırınca mikrofon da kapanır, sağırlık kalkınca önceki sessiz durumu döner.
/// </summary>
public sealed class DiscordService(IEventBus bus, ISettingsStore settings, ILogger<DiscordService> logger) : IHostedService
{
    public const string Topic = "discord";

    private readonly Lock _lock = new();
    private bool _muted;
    private bool _deafened;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        Publish();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public DiscordSnapshot ToggleMute()
    {
        var options = settings.Get<DiscordOptions>("discord");
        KeySender.SendCombo(options.MuteHotkey);
        lock (_lock)
        {
            // Sağırken "sessizi aç" Discord'da sağırlığı da kaldırır.
            if (_deafened)
            {
                _deafened = false;
                _muted = false;
            }
            else
            {
                _muted = !_muted;
            }
        }

        return Publish();
    }

    public DiscordSnapshot ToggleDeafen()
    {
        var options = settings.Get<DiscordOptions>("discord");
        KeySender.SendCombo(options.DeafenHotkey);
        lock (_lock)
        {
            _deafened = !_deafened;
        }

        return Publish();
    }

    /// <summary>Takip edilen durumu Discord'un gerçek durumuyla eşitlemek için (tuş göndermez).</summary>
    public DiscordSnapshot Reset(bool muted, bool deafened)
    {
        lock (_lock)
        {
            _muted = muted;
            _deafened = deafened;
        }

        logger.LogInformation("Discord durumu eşitlendi: sessiz={Muted}, sağır={Deafened}", muted, deafened);
        return Publish();
    }

    private DiscordSnapshot Publish()
    {
        DiscordSnapshot snapshot;
        lock (_lock)
        {
            snapshot = new DiscordSnapshot(_muted || _deafened, _deafened, "hotkey");
        }

        bus.PublishState(Topic, snapshot);
        return snapshot;
    }
}
