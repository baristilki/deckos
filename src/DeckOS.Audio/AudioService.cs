using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using DeckOS.Core.Messaging;

namespace DeckOS.Audio;

/// <summary>"audio" topic'i. Volume 0–100.</summary>
/// <param name="MutedApps">Ses karıştırıcıda sesi kapalı programlar (küçük harf işlem adı, ör. "chrome").</param>
public sealed record AudioSnapshot(
    int Volume,
    bool Muted,
    string? Output,
    bool MicAvailable,
    bool MicMuted,
    string? Input,
    string[] MutedApps);

/// <summary>
/// Varsayılan hoparlör ve mikrofonu izler; Windows'ta (klavye, ses karışımı) yapılan değişiklikler de
/// anında yayınlanır. Mikrofon sessizi, varsayılan "iletişim" ve "konsol" kayıt cihazlarının ikisine de
/// uygulanır: Discord, Teams vb. hangisini kullanırsa kullansın susar.
/// </summary>
public sealed class AudioService : BackgroundService, IMMNotificationClient
{
    public const string Topic = "audio";

    private readonly IEventBus _bus;
    private readonly ILogger<AudioService> _logger;
    private readonly Lock _lock = new();
    private MMDeviceEnumerator? _enumerator;
    private MMDevice? _output;
    private List<MMDevice> _inputs = [];
    private Timer? _debounce;
    private Timer? _rebind;

    public AudioService(IEventBus bus, ILogger<AudioService> logger)
    {
        _bus = bus;
        _logger = logger;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            _enumerator = new MMDeviceEnumerator();
            _enumerator.RegisterEndpointNotificationCallback(this);
            _debounce = new Timer(_ => Publish());
            _rebind = new Timer(_ => { Bind(); Publish(); });
            Bind();
            Publish();
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Ses cihazlarına erişilemedi: {Message}", ex.Message);
        }

        return Task.CompletedTask;
    }

    public override void Dispose()
    {
        try
        {
            _enumerator?.UnregisterEndpointNotificationCallback(this);
        }
        catch (Exception)
        {
            // Kapanırken COM hatası önemsiz.
        }

        Unbind();
        _debounce?.Dispose();
        _rebind?.Dispose();
        _enumerator?.Dispose();
        base.Dispose();
    }

    // ------------------------------------------------------------------ komutlar

    public void SetVolume(int percent) => WithOutput(d => d.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(percent, 0, 100) / 100f);

    public void StepVolume(int delta) => WithOutput(d =>
    {
        var current = d.AudioEndpointVolume.MasterVolumeLevelScalar * 100f;
        d.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(current + delta, 0f, 100f) / 100f;
    });

    public void SetMuted(bool? muted) => WithOutput(d => d.AudioEndpointVolume.Mute = muted ?? !d.AudioEndpointVolume.Mute);

    /// <summary>
    /// Tek bir programın sesi (Windows ses karıştırıcısındaki satırı): ör. yalnız videoyu çalan Chrome susar,
    /// oyun ve Discord duyulmaya devam eder. Programın tüm ses oturumlarına (Chrome'da birkaç tane olur) ve
    /// tüm çıkış cihazlarına uygulanır: SteelSeries Sonar gibi sürücüler programları farklı sanal cihazlara dağıtır.
    /// </summary>
    /// <param name="app">İşlem adı, küçük harf, .exe'siz (ör. "chrome", "spotify").</param>
    /// <param name="muted">null = tersine çevir.</param>
    /// <returns>Yeni durum; programın açık ses oturumu yoksa null.</returns>
    public bool? SetAppMuted(string app, bool? muted)
    {
        lock (_lock)
        {
            var sessions = AppSessions().Where(s => s.Process == app).ToList();
            if (sessions.Count == 0)
            {
                return null;
            }

            var target = muted ?? !sessions.All(s => s.Session.SimpleAudioVolume.Mute);
            foreach (var (session, _) in sessions)
            {
                session.SimpleAudioVolume.Mute = target;
            }

            ScheduleBroadcast();
            return target;
        }
    }

    /// <summary>Tüm etkin çıkış cihazlarındaki program ses oturumları (sistem sesleri hariç).</summary>
    private List<(AudioSessionControl Session, string Process)> AppSessions()
    {
        var list = new List<(AudioSessionControl, string)>();
        if (_enumerator is null)
        {
            return list;
        }

        var names = new Dictionary<uint, string?>();
        foreach (var device in _enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (device)
            {
                var manager = device.AudioSessionManager;
                manager.RefreshSessions();
                var sessions = manager.Sessions;
                for (var i = 0; i < sessions.Count; i++)
                {
                    var session = sessions[i];
                    var pid = session.GetProcessID;
                    if (pid == 0 || session.IsSystemSoundsSession)
                    {
                        continue;
                    }

                    if (!names.TryGetValue(pid, out var name))
                    {
                        try
                        {
                            using var process = Process.GetProcessById((int)pid);
                            name = process.ProcessName.ToLowerInvariant();
                        }
                        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                        {
                            name = null;
                        }

                        names[pid] = name;
                    }

                    if (name is not null)
                    {
                        list.Add((session, name));
                    }
                }
            }
        }

        return list;
    }

    private string[] MutedApps()
    {
        try
        {
            // Bir programın birden çok oturumu varsa hepsi sessizse "kapalı" say.
            return AppSessions()
                .GroupBy(s => s.Process)
                .Where(g => g.All(s => s.Session.SimpleAudioVolume.Mute))
                .Select(g => g.Key)
                .ToArray();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Program sesleri okunamadı");
            return [];
        }
    }

    /// <param name="muted">null = tersine çevir.</param>
    /// <returns>Yeni durum; mikrofon yoksa null.</returns>
    public bool? SetMicMuted(bool? muted)
    {
        lock (_lock)
        {
            if (_inputs.Count == 0)
            {
                return null;
            }

            // Tersine çevirirken: hepsi sessizse aç, değilse hepsini sustur.
            var target = muted ?? !_inputs.All(d => d.AudioEndpointVolume.Mute);
            foreach (var input in _inputs)
            {
                input.AudioEndpointVolume.Mute = target;
            }

            ScheduleBroadcast();
            return target;
        }
    }

    private void WithOutput(Action<MMDevice> action)
    {
        lock (_lock)
        {
            if (_output is null)
            {
                throw new InvalidOperationException("Ses çıkış cihazı yok.");
            }

            action(_output);
        }

        ScheduleBroadcast();
    }

    // ------------------------------------------------------------------ izleme

    private void Bind()
    {
        lock (_lock)
        {
            Unbind();
            if (_enumerator is null)
            {
                return;
            }

            _output = TryDefault(DataFlow.Render, Role.Multimedia);
            if (_output is not null)
            {
                _output.AudioEndpointVolume.OnVolumeNotification += OnVolume;
            }

            var inputs = new List<MMDevice>();
            foreach (var role in new[] { Role.Communications, Role.Console })
            {
                var device = TryDefault(DataFlow.Capture, role);
                if (device is not null && inputs.All(d => d.ID != device.ID))
                {
                    device.AudioEndpointVolume.OnVolumeNotification += OnVolume;
                    inputs.Add(device);
                }
            }

            _inputs = inputs;
        }
    }

    private void Unbind()
    {
        if (_output is not null)
        {
            _output.AudioEndpointVolume.OnVolumeNotification -= OnVolume;
            _output.Dispose();
            _output = null;
        }

        foreach (var input in _inputs)
        {
            input.AudioEndpointVolume.OnVolumeNotification -= OnVolume;
            input.Dispose();
        }

        _inputs = [];
    }

    private MMDevice? TryDefault(DataFlow flow, Role role)
    {
        try
        {
            return _enumerator!.HasDefaultAudioEndpoint(flow, role) ? _enumerator.GetDefaultAudioEndpoint(flow, role) : null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Varsayılan {Flow} cihazı alınamadı", flow);
            return null;
        }
    }

    private void OnVolume(AudioVolumeNotificationData data) => ScheduleBroadcast();

    // Ses kaydırıcısı sürüklenirken saniyede onlarca olay gelir: 60 ms'de bir yayınla.
    private void ScheduleBroadcast() => _debounce?.Change(60, Timeout.Infinite);

    private void Publish()
    {
        AudioSnapshot snapshot;
        lock (_lock)
        {
            try
            {
                snapshot = new AudioSnapshot(
                    Volume: _output is null ? 0 : (int)Math.Round(_output.AudioEndpointVolume.MasterVolumeLevelScalar * 100),
                    Muted: _output?.AudioEndpointVolume.Mute ?? false,
                    Output: _output?.FriendlyName,
                    MicAvailable: _inputs.Count > 0,
                    MicMuted: _inputs.Count > 0 && _inputs.All(d => d.AudioEndpointVolume.Mute),
                    Input: _inputs.Count > 0 ? _inputs[0].FriendlyName : null,
                    MutedApps: MutedApps());
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Ses durumu okunamadı; cihazlar yeniden bağlanacak");
                _rebind?.Change(500, Timeout.Infinite);
                return;
            }
        }

        _bus.PublishState(Topic, snapshot);
    }

    // ------------------------------------------------------------------ cihaz değişimi (COM geri çağrıları)

    // Varsayılan cihaz değişti (kulaklık takıldı vb.): yarım saniye sonra yeniden bağlan.
    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) => _rebind?.Change(500, Timeout.Infinite);

    public void OnDeviceStateChanged(string deviceId, DeviceState newState) => _rebind?.Change(500, Timeout.Infinite);

    public void OnDeviceAdded(string pwstrDeviceId) { }

    public void OnDeviceRemoved(string deviceId) => _rebind?.Change(500, Timeout.Infinite);

    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
}
