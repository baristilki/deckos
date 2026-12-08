using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using DeckOS.Core.Messaging;

namespace DeckOS.Audio;

/// <summary>"audio" topic'i. Volume 0–100.</summary>
/// <param name="MutedApps">Ses karıştırıcıda sesi kapalı programlar (küçük harf işlem adı, ör. "chrome").</param>
/// <param name="Outputs">Etkin ses çıkış cihazlarının adları (çıkış değiştirme butonu için).</param>
public sealed record AudioSnapshot(
    int Volume,
    bool Muted,
    string? Output,
    bool MicAvailable,
    bool MicMuted,
    string? Input,
    string[] MutedApps,
    string[] Outputs);

/// <summary>"mixer" topic'inde bir program: Windows ses karıştırıcısındaki satırı.</summary>
/// <param name="Key">İşlem adı, küçük harf (ör. "chrome"); komutlarda "app" olarak gönderilir.</param>
/// <param name="Playing">Şu an ses çıkarıyor mu.</param>
public sealed record MixerApp(string Key, string Name, int Volume, bool Muted, bool Playing);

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
    private Timer? _mixer;
    private readonly ITopicWatchers _watchers;
    private readonly Dictionary<int, (string Name, string? Path)> _processInfo = new();
    private readonly Dictionary<string, string> _appPaths = new(StringComparer.Ordinal);
    private string? _lastMixer;

    public const string MixerTopic = "mixer";

    public AudioService(IEventBus bus, ITopicWatchers watchers, ILogger<AudioService> logger)
    {
        _watchers = watchers;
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
            // Ses karıştırıcı: yalnız bir cihaz o widget'ı gösterirken saniyede bir okunur.
            _mixer = new Timer(_ => { if (_watchers.HasSubscriber(MixerTopic)) { PublishMixer(); } }, null, 1000, 1000);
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
        _mixer?.Dispose();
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
            _mixer?.Change(80, 1000);
            return target;
        }
    }

    /// <summary>Tek programın ses seviyesi (0–100), tüm oturumlarına. Programın ses oturumu yoksa false.</summary>
    public bool SetAppVolume(string app, int percent)
    {
        lock (_lock)
        {
            var sessions = AppSessions().Where(s => s.Process == app).ToList();
            foreach (var (session, _) in sessions)
            {
                session.SimpleAudioVolume.Volume = Math.Clamp(percent, 0, 100) / 100f;
            }

            _mixer?.Change(150, 1000);
            return sessions.Count > 0;
        }
    }

    private string[] OutputNames()
    {
        if (_enumerator is null)
        {
            return [];
        }

        var names = new List<string>();
        foreach (var device in _enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (device)
            {
                names.Add(device.FriendlyName);
            }
        }

        names.Sort(StringComparer.CurrentCultureIgnoreCase);
        return names.ToArray();
    }

    /// <summary>
    /// Varsayılan çıkışı değiştirir. names boşsa tüm etkin cihazlar arasında, doluysa yalnız bunlar arasında
    /// sıradakine geçer (ör. kulaklık ↔ hoparlör). Ad, cihaz adının bir parçası olabilir.
    /// </summary>
    /// <returns>Yeni çıkışın adı; uygun cihaz yoksa null.</returns>
    public string? CycleOutput(IReadOnlyList<string> names)
    {
        lock (_lock)
        {
            if (_enumerator is null)
            {
                return null;
            }

            var devices = _enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
            try
            {
                var candidates = names.Count == 0
                    ? devices.OrderBy(d => d.FriendlyName, StringComparer.CurrentCultureIgnoreCase).ToList()
                    : names.Select(n => devices.FirstOrDefault(d => d.FriendlyName.Equals(n, StringComparison.CurrentCultureIgnoreCase))
                                        ?? devices.FirstOrDefault(d => d.FriendlyName.Contains(n, StringComparison.CurrentCultureIgnoreCase)))
                        .Where(d => d is not null).Select(d => d!).DistinctBy(d => d.ID).ToList();
                if (candidates.Count == 0)
                {
                    return null;
                }

                var current = _output?.ID;
                var index = candidates.FindIndex(d => d.ID == current);
                var next = candidates[(index + 1) % candidates.Count];
                PolicyConfig.SetDefault(next.ID);
                _logger.LogInformation("Ses çıkışı: {Name}", next.FriendlyName);
                return next.FriendlyName;
            }
            finally
            {
                foreach (var d in devices)
                {
                    d.Dispose();
                }
            }
        }
    }

    /// <summary>Karıştırıcıdaki programın exe yolu (ikonu için).</summary>
    public string? AppPath(string app)
    {
        lock (_lock)
        {
            return _appPaths.TryGetValue(app, out var path) ? path : null;
        }
    }

    private void PublishMixer()
    {
        MixerApp[] apps;
        lock (_lock)
        {
            try
            {
                // audiodg: Windows'un kendi ses işlemi ("Ses Aygıtı Grafik Yalıtımı"), kullanıcı programı değil.
                var groups = AppSessions().Where(s => s.Process != "audiodg").GroupBy(s => s.Process);
                _appPaths.Clear();
                var list = new List<MixerApp>();
                foreach (var g in groups)
                {
                    var (name, path) = DescribeProcess(g.Key, g.First().Session);
                    if (path is not null)
                    {
                        _appPaths[g.Key] = path;
                    }

                    list.Add(new MixerApp(
                        g.Key,
                        name,
                        (int)Math.Round(g.Max(s => s.Session.SimpleAudioVolume.Volume) * 100),
                        g.All(s => s.Session.SimpleAudioVolume.Mute),
                        g.Any(s => s.Session.State == AudioSessionState.AudioSessionStateActive)));
                }

                apps = list.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Ses karıştırıcı okunamadı");
                return;
            }
        }

        var key = string.Join(";", apps.Select(a => $"{a.Key}|{a.Volume}|{a.Muted}|{a.Playing}|{a.Name}"));
        if (key == _lastMixer)
        {
            return;
        }

        _lastMixer = key;
        _bus.PublishState(MixerTopic, new { apps });
    }

    /// <summary>Programın görünen adı (exe'nin açıklaması: "Google Chrome", "Discord") ve yolu; işlem kimliğine göre önbellekli.</summary>
    private (string Name, string? Path) DescribeProcess(string process, AudioSessionControl session)
    {
        var pid = (int)session.GetProcessID;
        if (_processInfo.TryGetValue(pid, out var known))
        {
            return known;
        }

        string? path = null;
        string? description = null;
        try
        {
            using var p = Process.GetProcessById(pid);
            path = p.MainModule?.FileName;
            if (path is not null)
            {
                description = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or FileNotFoundException)
        {
        }

        var name = !string.IsNullOrWhiteSpace(description) && description.Length <= 40
            ? description
            : char.ToUpperInvariant(process[0]) + process[1..];
        if (_processInfo.Count > 200)
        {
            _processInfo.Clear();
        }

        _processInfo[pid] = (name, path);
        return (name, path);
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
                    MutedApps: MutedApps(),
                    Outputs: OutputNames());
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
