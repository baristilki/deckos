using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using DeckOS.Core.Messaging;

namespace DeckOS.Shortcuts;

/// <summary>"discord" topic'i. Mode: "ui" = Discord bulundu, durum Discord'dan okunuyor; "offline" = Discord açık değil.</summary>
public sealed record DiscordSnapshot(bool Muted, bool Deafened, string Mode);

/// <summary>
/// Discord sessiz/sağır. Discord'un kendi düğmelerine erişilebilirlik arayüzüyle basar (<see cref="DiscordUi"/>):
/// hangi pencere önde olursa olsun, Discord simge durumunda ya da tepsideyken de çalışır, ayar gerektirmez.
/// Durum Discord'dan okunur: Discord'da elle değiştirilse de tablet birkaç saniye içinde görür.
/// </summary>
public sealed class DiscordService(IEventBus bus, ITopicWatchers watchers, ILogger<DiscordService> logger) : BackgroundService
{
    public const string Topic = "discord";

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    private readonly DiscordUi _ui = new();
    private readonly Lock _lock = new();
    private DiscordSnapshot? _last;

    public DiscordSnapshot ToggleMute() => Press(deafen: false);

    public DiscordSnapshot ToggleDeafen() => Press(deafen: true);

    /// <summary>Eski istemciler için: artık durum Discord'dan okunduğu için yalnızca yeniden okur.</summary>
    public DiscordSnapshot Reset() => Publish(_ui.Read());

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Publish(null);
        using var timer = new PeriodicTimer(PollInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            if (!watchers.HasSubscriber(Topic))
            {
                continue;
            }

            try
            {
                Publish(_ui.Read());
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                logger.LogDebug("Discord durumu okunamadı: {Message}", ex.Message);
            }
        }
    }

    private DiscordSnapshot Press(bool deafen)
    {
        var state = _ui.Press(deafen)
                    ?? throw new InvalidOperationException("Discord bulunamadı. Discord açık ve giriş yapılmış olmalı.");
        return Publish(state);
    }

    private DiscordSnapshot Publish(DiscordUi.State? state)
    {
        var snapshot = state is null
            ? new DiscordSnapshot(false, false, "offline")
            : new DiscordSnapshot(state.Muted || state.Deafened, state.Deafened, "ui");
        lock (_lock)
        {
            if (snapshot == _last)
            {
                return snapshot;
            }

            _last = snapshot;
        }

        bus.PublishState(Topic, snapshot);

        return snapshot;
    }
}
