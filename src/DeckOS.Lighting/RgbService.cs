using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenRGB.NET;
using DeckOS.Core.Hardware;
using DeckOS.Core.Lighting;
using DeckOS.Core.Messaging;
using DeckOS.Core.Settings;

namespace DeckOS.Lighting;

/// <param name="Name">OpenRGB mod adı ("static" = sabit renk).</param>
/// <param name="Devices">Bu efekti destekleyen cihaz sayısı.</param>
/// <param name="UsesColor">Seçili rengi kullanıyor mu (Nefes evet, Spektrum hayır).</param>
public sealed record RgbEffect(string Name, int Devices, bool UsesColor);

/// <summary>Cihaz ve o cihazın kayıtlı ışık durumu.</summary>
public sealed record RgbDevice(
    int Index,
    string Name,
    string Type,
    int Leds,
    bool On,
    string Color,
    int Brightness,
    string Effect,
    IReadOnlyList<RgbEffect> Effects,
    bool Linked = true);

/// <summary>"rgb" topic'i. On/Color/Brightness/Effect: ilk cihazın durumu (geriye uyumluluk ve "Tümü" görünümü).</summary>
public sealed record RgbSnapshot(
    bool Connected,
    string? Reason,
    bool On,
    string Color,
    int Brightness,
    string Effect,
    IReadOnlyList<RgbEffect> Effects,
    IReadOnlyList<RgbDevice> Devices,
    IReadOnlyList<string>? Hidden = null,
    double Speed = 1);

/// <summary>
/// OpenRGB SDK üzerinden RGB cihazlarını cihaz bazında yönetir: her cihazın kendi açık/kapalı, renk, parlaklık
/// ve efekt durumu vardır ("klavye ve fare kapalı, RAM mavi" gibi). Durum config/state.json'da saklanır.
/// Komutlarda cihaz adı verilmezse tüm cihazlara uygulanır.
///
/// OpenRGB çalışmıyorsa (ayar açıksa) onu arka planda başlatır — ama sensörler (LHM) açılışını bitirdikten
/// sonra: ikisi anakart çiplerini aynı anda tararsa LHM anakart sensör çipini bulamıyor (fanlar kaybolur).
/// Bağlanınca ışıklara dokunmaz; yalnız kullanıcı komutuyla değişir.
/// OpenRgbClient thread-safe değil: tüm erişim <see cref="_gate"/> ile sıralanır.
/// </summary>
public sealed class RgbService(
    IEventBus bus,
    ISettingsStore settings,
    IStateStore state,
    IHardwareReady hardware,
    IEnumerable<IExternalLights> externalSources,
    SystemPower power,
    IAppTakeover takeover,
    ILogger<RgbService> logger) : BackgroundService
{
    /// <summary>Uykudan dönüş zamanı + bekleme; dolunca bağlantı yenilenir ve tüm kayıtlı ayarlar yeniden uygulanır.</summary>
    private DateTime? _reapplyAt;

    public const string Topic = "rgb";
    private const string StateKey = "rgb";

    // ------------------------------------------------------------------ OpenRGB dışı ışıklar (Lian Li)

    private readonly IExternalLights[] _externals = externalSources.ToArray();
    private readonly HashSet<string> _restoredExternal = new(StringComparer.Ordinal);

    private IEnumerable<(IExternalLights Source, ExternalLight Light)> ExternalLights() =>
        _externals.SelectMany(src => src.Lights.Select(l => (src, l)));

    private bool VisibleName(string name)
    {
        var exclude = settings.Get<RgbOptions>("rgb").ExcludeDevices;
        return !exclude.Any(x => name.Contains(x, StringComparison.OrdinalIgnoreCase));
    }

    private LightState StateOf(string name)
    {
        _states ??= new Dictionary<string, LightState>();
        if (!_states.TryGetValue(name, out var s))
        {
            s = new LightState();
            _states[name] = s;
        }

        return s;
    }

    /// <summary>Donanım efekti adı → en yakın yazılım efekti (Lian Li yalnız yazılım efekti oynatır).</summary>
    private static string? SoftwareFor(string effect)
    {
        if (string.Equals(effect, "static", StringComparison.OrdinalIgnoreCase))
        {
            return "static";
        }

        if (IsSoftware(effect))
        {
            return SoftwareEffects.ContainsKey(effect) ? effect.ToLowerInvariant() : null;
        }

        var candidates = Aliases.TryGetValue(effect, out var alias) ? alias : [effect];
        foreach (var (sw, names) in SoftwareFallback)
        {
            if (names.Any(n => candidates.Contains(n, StringComparer.OrdinalIgnoreCase)))
            {
                return sw;
            }
        }

        return null;
    }

    /// <summary>Kayıtlı ayarı yeni görünen Lian Li ışıklarına uygular (bilgisayar açılışında).</summary>
    private void RestoreExternals()
    {
        lock (_restoredExternal)
        {
            RestoreExternalsLocked();
        }
    }

    private void RestoreExternalsLocked()
    {
        foreach (var (source, light) in ExternalLights())
        {
            if (!VisibleName(light.Name) || !_restoredExternal.Add(light.Name))
            {
                continue;
            }

            if (_states is not null && _states.TryGetValue(light.Name, out var s))
            {
                source.Apply(light.Name, s.On, s.Color, s.Brightness, s.Effect, _speed);
                logger.LogInformation("{Device}: kayıtlı ışık ayarı uygulandı", light.Name);
            }
        }
    }

    // Efekt olarak sunulmayan modlar: kapatma ve doğrudan renk zaten ayrı düğmeler.
    private static readonly HashSet<string> NonEffectModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Off", "Direct", "Static", "Custom",
    };

    // Eski kısa adlar → mod adı adayları.
    private static readonly Dictionary<string, string[]> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["breathing"] = ["Breathing", "Breath"],
        ["rainbow"] = ["Spectrum Cycle", "Rainbow Wave", "Rainbow", "Color Cycle", "Color Wave", "Spectrum"],
    };

    /// <summary>
    /// Yazılım efektleri: cihazın kendi efekti yoksa (ör. anakart ARGB yalnız "Direct" sunar) sunucu renkleri
    /// saniyede ~20 kez kendisi hesaplayıp gönderir. Ad → seçili rengi kullanıyor mu.
    /// </summary>
    private static readonly Dictionary<string, bool> SoftwareEffects = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sw:breathing"] = true,
        ["sw:spectrum"] = false,
        ["sw:rainbow"] = false,
        ["sw:wave"] = true,
    };

    private static bool IsSoftware(string effect) => effect.StartsWith("sw:", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// I2C/SMBus cihazlarına (RAM, ekran kartı) yazılım efekti gönderilmez: her kare veriyolunda onlarca ms sürüyor,
    /// OpenRGB'nin kuyruğu tıkanıyor ve TÜM cihazlar ~3 kare/sn'ye düşüyordu (ölçüldü). Bunlarda en yakın donanım efekti.
    /// </summary>
    private static readonly Dictionary<string, string[]> SoftwareFallback = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sw:breathing"] = ["Breathing", "Breath"],
        ["sw:spectrum"] = ["Spectrum Cycle", "Spectrum", "Color Cycle"],
        ["sw:rainbow"] = ["Rainbow Wave", "Rainbow", "Spectrum Cycle", "Spectrum"],
        ["sw:wave"] = ["Wave", "Color Wave", "Slide", "Breathing", "Breath"],
    };

    private static bool SlowBus(Device device) =>
        device.Location.StartsWith("I2C", StringComparison.OrdinalIgnoreCase)
        || device.Location.StartsWith("SMBus", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Yazılım efekti hiç gönderilmeyen cihaz: ekran kartı (I2C üzerinden sürekli yazmak oyunda takılma yapabilir) —
    /// en yakın donanım efektine geçer. RAM de yavaş veriyolunda ama kare hızı sınırlanarak (10/sn) yazılım
    /// efektine katılır: iki çubuk da aynı efekti ve diğer cihazlarla aynı senkronu alır.
    /// </summary>
    private static bool NoSoftware(Device device) => SlowBus(device) && device.Type != DeviceType.Dram;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private OpenRgbModeWriter? _modes;

    /// <summary>Mod (efekt) değiştirici: OpenRGB.NET UpdateMode hatalı (bkz. OpenRgbModeWriter).</summary>
    private OpenRgbModeWriter Modes
    {
        get
        {
            var options = settings.Get<RgbOptions>("rgb");
            return _modes ??= new OpenRgbModeWriter(options.Host, options.Port);
        }
    }
    private OpenRgbClient? _client;
    private Process? _startedProcess;
    private Device[] _devices = [];
    private string? _reason = "Bağlanıyor";
    private Dictionary<string, LightState>? _states;

    /// <summary>Tüm yazılım efektlerinin hız çarpanı (Yavaş 0,5 · Normal 1 · Hızlı 2 · Çok hızlı 3). state.json → "rgbSpeed".</summary>
    private double _speed = 1;

    private const string SpeedKey = "rgbSpeed";

    public sealed class SpeedState
    {
        public double Value { get; set; } = 1;
    }

    /// <summary>Cihazın "Tümü" kilidi: bağlıysa Tümü komutları ona da uygulanır.</summary>
    public async Task<string?> SetLinkedAsync(string device, bool linked)
    {
        await _gate.WaitAsync();
        try
        {
            StateOf(device).Linked = linked;
            state.Set(StateKey, _states!);
        }
        finally
        {
            _gate.Release();
        }

        Publish();
        return null;
    }

    /// <summary>Efekt hızı (tüm cihazlar birlikte: senkron kalsınlar diye cihaz başına değil).</summary>
    public async Task<string?> SetSpeedAsync(double speed)
    {
        await _gate.WaitAsync();
        try
        {
            _speed = Math.Clamp(speed, 0.25, 4);
            state.Set(SpeedKey, new SpeedState { Value = _speed });
            foreach (var (source, light) in ExternalLights())
            {
                if (VisibleName(light.Name) && _states is not null && _states.TryGetValue(light.Name, out var s))
                {
                    source.Apply(light.Name, s.On, s.Color, s.Brightness, s.Effect, _speed);
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        Publish();
        return null;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        _states = state.Get<Dictionary<string, LightState>>(StateKey) ?? new Dictionary<string, LightState>();
        _speed = Math.Clamp(state.Get<SpeedState>(SpeedKey)?.Value ?? 1, 0.25, 4);
        var startAttempted = false;
        _ = Task.Run(() => AnimateAsync(stoppingToken), stoppingToken);
        // Uykudan (S3) dönüşte RAM, ekran kartı, anakart ve USB cihazları üretici ışığına döner.
        // USB aygıtları yeniden tanınsın diye birkaç saniye beklenir.
        power.Resumed += () => _reapplyAt = DateTime.UtcNow.AddSeconds(6);
        foreach (var source in _externals)
        {
            source.Changed += () =>
            {
                RestoreExternals();
                Publish();
            };
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var options = settings.Get<RgbOptions>("rgb");
            if (!options.Enabled)
            {
                await SetDisconnected("RGB ayarlarda kapalı");
                await Delay(TimeSpan.FromSeconds(10), stoppingToken);
                continue;
            }

            if (_rescanAt is { } rescan && DateTime.UtcNow >= rescan && _client is { Connected: true })
            {
                _rescanAt = null;
                await RescanAsync();
            }

            if (_reapplyAt is { } due && DateTime.UtcNow >= due)
            {
                _reapplyAt = null;
                await ResetAfterResumeAsync();
            }

            if (_client is not { Connected: true })
            {
                if (TryConnect(options))
                {
                    logger.LogInformation("OpenRGB'ye bağlanıldı: {Count} cihaz", _devices.Length);
                }
                else if (options.AutoStart && !startAttempted)
                {
                    startAttempted = true;
                    await WaitForSensorsAsync(stoppingToken);
                    StartOpenRgb(options);
                }
            }

            StopConflictingApps(options);
            RestoreExternals();
            if (_client is { Connected: true })
            {
                await PrepareDevicesAsync(options);
            }

            Publish();
            await Delay(TimeSpan.FromSeconds(_client is { Connected: true } ? 10 : 3), stoppingToken);
            if (_client is { Connected: true })
            {
                await RefreshDevicesAsync();
            }
        }
    }

    // ------------------------------------------------------------------ açılışta hazırlık

    /// <summary>Uygulandığı bilinen cihazlar; bağlantı kopunca sıfırlanır (OpenRGB yeniden başlarsa tekrar uygula).</summary>
    private readonly HashSet<string> _restored = new(StringComparer.Ordinal);

    /// <summary>
    /// ARGB bölgelerini boyutlandırır ve kayıtlı ışık ayarlarını yeni görünen cihazlara uygular.
    /// Bilgisayar yeniden başlayınca cihazlar kendi (üretici) ayarında açılır; bu olmadan ışıklar değişmezdi.
    /// Logitech gibi cihazlar OpenRGB'ye birkaç saniye geç düşer, bu yüzden her turda yeni gelen kontrol edilir.
    /// </summary>
    private async Task PrepareDevicesAsync(RgbOptions options)
    {
        await _gate.WaitAsync();
        try
        {
            var client = _client!;
            var resized = false;
            foreach (var device in _devices)
            {
                foreach (var zone in device.Zones)
                {
                    if (zone.LedsMax == 0 || zone.LedsMin == zone.LedsMax)
                    {
                        continue; // boyutu sabit bölge
                    }

                    var wanted = options.ZoneSizes.TryGetValue($"{device.Name}/{zone.Name}", out var exact) ? exact
                        : options.ZoneSizes.TryGetValue(zone.Name, out var byZone) ? byZone
                        : zone.LedCount == 0 ? options.DefaultZoneLeds
                        : (int)zone.LedCount;
                    wanted = (int)Math.Clamp(wanted, zone.LedsMin, zone.LedsMax);
                    if (wanted > 0 && wanted != zone.LedCount)
                    {
                        client.ResizeZone(device.Index, zone.Index, wanted);
                        resized = true;
                        logger.LogInformation("{Device} / {Zone}: {Count} LED olarak ayarlandı", device.Name, zone.Name, wanted);
                    }
                }
            }

            if (resized)
            {
                _devices = client.GetAllControllerData();
            }

            foreach (var device in _devices)
            {
                if (!Visible(device) || _restored.Contains(device.Name))
                {
                    // Zaten uygulanmış: sabit renk / kapalıysa tazele. Kablosuz fare uykudan uyanınca kendi
                    // (hafızadaki) ışığını açıyor; böylece en geç bir turda (10 sn) tekrar söner.
                    if (Visible(device) && _states is not null && _states.TryGetValue(device.Name, out var keep)
                        && (!keep.On || keep.Effect == "static"))
                    {
                        try
                        {
                            Apply(device, keep);
                        }
                        catch (Exception ex)
                        {
                            logger.LogDebug("{Device}: tazeleme başarısız: {Message}", device.Name, ex.Message);
                        }
                    }

                    continue;
                }

                _restored.Add(device.Name);
                if (_states is not null && _states.TryGetValue(device.Name, out var saved))
                {
                    // Eski kayıt: yavaş veriyolundaki cihazda yazılım efekti → en yakın donanım efekti.
                    if (IsSoftware(saved.Effect) && NoSoftware(device))
                    {
                        saved.Effect = (SoftwareFallback.TryGetValue(saved.Effect, out var names)
                            ? FindMode(device, names)?.Name : null) ?? "static";
                        state.Set(StateKey, _states);
                    }

                    try
                    {
                        Apply(device, saved);
                        logger.LogInformation("{Device}: kayıtlı ışık ayarı uygulandı", device.Name);
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning("{Device}: kayıtlı ışık ayarı uygulanamadı: {Message}", device.Name, ex.Message);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning("OpenRGB cihaz hazırlığı başarısız: {Message}", ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Uykudan dönüş: OpenRGB bağlantısını yenile, tüm cihazlara kayıtlı ayarı yeniden yaz.</summary>
    private async Task ResetAfterResumeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            _client?.Dispose();
            _client = null;
            _devices = [];
            _restored.Clear();
            _reason = "Uykudan dönüldü, yeniden bağlanıyor";
        }
        finally
        {
            _gate.Release();
        }

        logger.LogInformation("Uykudan dönüş: ışık ayarları yeniden uygulanıyor");
    }

    /// <summary>Ayarda açıksa ışıkları geri ezen üretici programlarını kapatır (her turda: kendilerini yeniden açarlar).</summary>
    private void StopConflictingApps(RgbOptions options)
    {
        if (!options.StopConflictingApps)
        {
            return;
        }

        if (takeover.StopProcesses(options.ConflictingApps, "ayar: rgb.stopConflictingApps") > 0 && _client is { Connected: true })
        {
            // Kapatılan program bir cihazı (ör. G HUB → Logitech fare) tutuyor olabilir: bırakması için biraz bekleyip
            // OpenRGB'ye yeniden taratılır; yoksa cihaz OpenRGB yeniden başlayana kadar görünmez.
            _rescanAt = DateTime.UtcNow.AddSeconds(4);
        }
    }

    private DateTime? _rescanAt;

    private async Task RescanAsync()
    {
        await _gate.WaitAsync();
        try
        {
            Modes.RequestRescan();
            logger.LogInformation("OpenRGB cihazları yeniden tarıyor (ışığı tutan program kapatıldı)");
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
        {
            logger.LogInformation("OpenRGB yeniden taraması istenemedi: {Message}", ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        _client?.Dispose();
        _client = null;
        if (_startedProcess is { HasExited: false })
        {
            try
            {
                _startedProcess.Kill();
                logger.LogInformation("Başlatılan OpenRGB kapatıldı");
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
        }
    }

    // ------------------------------------------------------------------ komutlar (device null = tüm cihazlar)

    public Task<string?> SetColorAsync(string hex, string? device) => Run(device, (d, s) =>
    {
        if (!TryParseHex(hex, out _, out _, out _))
        {
            return "Geçersiz renk";
        }

        s.Color = "#" + hex.TrimStart('#').ToLowerInvariant();
        s.On = true;
        // Rengi kullanmayan efektteyken (Spektrum vb.) renk seçmek = o renkte sabit ışık istemek.
        if (IsSoftware(s.Effect)
                ? !SoftwareEffects.GetValueOrDefault(s.Effect)
                : s.Effect != "static" && FindMode(d, [s.Effect]) is { } mode && !UsesColor(mode))
        {
            s.Effect = "static";
        }

        return null;
    }, (name, s) =>
    {
        if (!TryParseHex(hex, out _, out _, out _))
        {
            return "Geçersiz renk";
        }

        s.Color = "#" + hex.TrimStart('#').ToLowerInvariant();
        s.On = true;
        if (IsSoftware(s.Effect) && !SoftwareEffects.GetValueOrDefault(s.Effect))
        {
            s.Effect = "static";
        }

        return null;
    });

    public Task<string?> SetBrightnessAsync(int percent, string? device) => Run(device, (_, s) =>
    {
        s.Brightness = Math.Clamp(percent, 5, 100);
        s.On = true;
        return null;
    }, (_, s) =>
    {
        s.Brightness = Math.Clamp(percent, 5, 100);
        s.On = true;
        return null;
    });

    public Task<string?> SetEffectAsync(string effect, string? device) => Run(device, (d, s) =>
    {
        if (string.Equals(effect, "static", StringComparison.OrdinalIgnoreCase))
        {
            s.Effect = "static";
        }
        else if (IsSoftware(effect) && NoSoftware(d))
        {
            var fallback = SoftwareFallback.TryGetValue(effect, out var names) ? FindMode(d, names)?.Name : null;
            if (fallback is null && device is not null)
            {
                return $"{d.Name} bu efekti desteklemiyor";
            }

            s.Effect = fallback ?? "static";
        }
        else if (IsSoftware(effect))
        {
            if (!SoftwareEffects.ContainsKey(effect) || !HasDirect(d))
            {
                if (device is not null)
                {
                    return $"{d.Name} bu efekti desteklemiyor";
                }

                s.Effect = "static";
            }
            else
            {
                s.Effect = effect.ToLowerInvariant();
            }
        }
        else
        {
            var candidates = Aliases.TryGetValue(effect, out var alias) ? alias : [effect];
            var resolved = FindMode(d, candidates)?.Name;
            // Bu cihazda yoksa: tek cihaz hedefleniyorsa hata (durum değişmez), "tümü"nde o cihaz sabit renge geçer.
            if (resolved is null && device is not null)
            {
                return $"{d.Name} bu efekti desteklemiyor";
            }

            s.Effect = resolved ?? "static";
        }

        s.On = true;
        return null;
    }, (name, s) =>
    {
        // Lian Li yalnız yazılım efektleri oynatır: donanım efekti adı en yakın karşılığına çevrilir.
        var sw = SoftwareFor(effect);
        if (sw is null && device is not null)
        {
            return $"{name} bu efekti desteklemiyor";
        }

        s.Effect = sw ?? "static";
        s.On = true;
        return null;
    });

    public Task<string?> SetPowerAsync(bool? on, string? device)
    {
        // "Tümü"nde tersine çevirme: herhangi biri açıksa hepsini kapat, hepsi kapalıysa hepsini aç.
        bool? target = on;
        if (target is null && device is null)
        {
            target = !(_devices.Any(d => Visible(d) && StateOf(d).Linked && StateOf(d).On)
                       || ExternalLights().Any(x => VisibleName(x.Light.Name) && StateOf(x.Light.Name).Linked && StateOf(x.Light.Name).On));
        }

        return Run(device, (_, s) =>
        {
            s.On = target ?? !s.On;
            return null;
        }, (_, s) =>
        {
            s.On = target ?? !s.On;
            return null;
        });
    }

    // ------------------------------------------------------------------ uygulama

    /// <summary>Hedef cihazların durumunu değiştirir, ışığa uygular, kaydeder ve yayınlar.</summary>
    private async Task<string?> Run(
        string? deviceName,
        Func<Device, LightState, string?> change,
        Func<string, LightState, string?> externalChange)
    {
        await _gate.WaitAsync();
        try
        {
            var externals = ExternalLights()
                .Where(x => VisibleName(x.Light.Name)
                            && (deviceName is null
                                ? StateOf(x.Light.Name).Linked
                                : string.Equals(x.Light.Name, deviceName, StringComparison.Ordinal)))
                .ToList();
            if (_client is not { Connected: true } && externals.Count == 0)
            {
                return _reason ?? "OpenRGB'ye bağlı değil";
            }

            var targets = _client is { Connected: true }
                ? _devices.Where(d => Visible(d)
                                      && (deviceName is null
                                          ? StateOf(d).Linked // "Tümü" yalnız kilitli (bağlı) cihazlara gider
                                          : string.Equals(d.Name, deviceName, StringComparison.Ordinal)))
                    .ToList()
                : [];
            if (targets.Count == 0 && externals.Count == 0)
            {
                return deviceName is null ? "Kontrol edilecek ışıklı cihaz yok" : $"Cihaz bulunamadı: {deviceName}";
            }

            foreach (var (source, light) in externals)
            {
                var s = StateOf(light.Name);
                var error = externalChange(light.Name, s);
                if (error is not null)
                {
                    return error;
                }

                source.Apply(light.Name, s.On, s.Color, s.Brightness, s.Effect, _speed);
            }

            foreach (var device in targets)
            {
                var s = StateOf(device);
                var error = change(device, s);
                if (error is not null)
                {
                    return error;
                }

                try
                {
                    Apply(device, s);
                }
                catch (Exception ex)
                {
                    logger.LogWarning("{Device}: ışık ayarlanamadı: {Message}", device.Name, ex.Message);
                }
            }

            state.Set(StateKey, _states!);
            return null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "RGB komutu uygulanamadı");
            return "OpenRGB komutu başarısız: " + ex.Message;
        }
        finally
        {
            _gate.Release();
            Publish();
        }
    }

    private void Apply(Device device, LightState s)
    {
        var client = _client!;
        TryParseHex(s.Color, out var r, out var g, out var b);
        var scale = s.Brightness / 100.0;
        var color = new Color((byte)(r * scale), (byte)(g * scale), (byte)(b * scale));

        if (!s.On)
        {
            // Cihazın kendi "Off" modu varsa onu kullan, yoksa siyah.
            if (FindMode(device, ["Off"]) is { } off)
            {
                Modes.UpdateMode(device.Index, off, null);
            }
            else
            {
                SetDirect(device, new Color(0, 0, 0));
            }

            return;
        }

        if (IsSoftware(s.Effect))
        {
            // Direct moda geç; renkleri animasyon döngüsü (AnimateAsync) gönderir.
            SetDirect(device, color);
            return;
        }

        if (s.Effect != "static" && FindMode(device, [s.Effect]) is { } mode)
        {
            // Mod kendi renklerini istiyorsa (ör. Nefes) seçili rengi ver; spektrum gibi modlar renk almaz.
            Color[]? colors = null;
            if (mode.ColorMode == ColorMode.ModeSpecific && mode.ColorMax > 0)
            {
                // OpenRGB, modun şu anki renk dizisi kadar renk ister (ör. Kingston "Breath" = 10); azı reddedilir.
                colors = Enumerable.Repeat(color, ModeColorCount(mode)).ToArray();
            }

            Modes.UpdateMode(device.Index, mode, colors);
            return;
        }

        SetDirect(device, color);
    }

    /// <summary>"Direct" (yoksa sabit/özel) moda alıp tüm LED'leri aynı renge boyar.</summary>
    private void SetDirect(Device device, Color color)
    {
        var client = _client!;
        var direct = FindMode(device, ["Direct", "Static", "Custom"]);
        if (direct is null)
        {
            client.SetCustomMode(device.Index);
        }
        else
        {
            Modes.UpdateMode(device.Index, direct, direct.ColorMode == ColorMode.ModeSpecific && direct.ColorMax > 0
                    ? Enumerable.Repeat(color, ModeColorCount(direct)).ToArray()
                    : null);
        }

        client.UpdateLeds(device.Index, Enumerable.Repeat(color, device.Leds.Length).ToArray());
    }

    /// <summary>Yazılım efekti çizilebilir mi: doğrudan LED modu olan, hızlı veriyolundaki (USB/HID) cihaz.</summary>
    private static bool HasDirect(Device device) =>
        !NoSoftware(device) && device.Modes.Any(m => string.Equals(m.Name, "Direct", StringComparison.OrdinalIgnoreCase)
                              && m.ColorMode == ColorMode.PerLed);

    private readonly Dictionary<string, Task> _animators = new(StringComparer.Ordinal);
    private readonly Stopwatch _effectClock = Stopwatch.StartNew();

    /// <summary>
    /// Yazılım efektindeki her cihaz için ayrı bir çizici başlatır. Her çizici kendi OpenRGB bağlantısını kullanır
    /// ve bir kareyi cihaz işlemeden yenisini göndermez: anakart (240 LED) ~7, kablosuz fare daha az kare/sn
    /// işleyebiliyor; ortak bağlantıdan 20 kare/sn basınca kareler kuyrukta birikip efekt takılıyor, diğer
    /// cihazlar da yavaşlıyordu (ölçüldü). Ayrı bağlantıda yavaş cihaz yalnız kendini yavaşlatır.
    /// </summary>
    private async Task AnimateAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await Delay(TimeSpan.FromMilliseconds(250), ct);
            if (_client is not { Connected: true } || _states is null)
            {
                continue;
            }

            foreach (var device in _devices)
            {
                if (Visible(device) && HasDirect(device) && Animated(device.Name)
                    && !(_animators.TryGetValue(device.Name, out var running) && !running.IsCompleted))
                {
                    _animators[device.Name] = Task.Run(() => AnimateDeviceAsync(device.Name, ct), ct);
                }
            }
        }
    }

    private bool Animated(string name) =>
        _states is not null && _states.TryGetValue(name, out var s) && s.On && IsSoftware(s.Effect);

    private async Task AnimateDeviceAsync(string name, CancellationToken ct)
    {
        var options = settings.Get<RgbOptions>("rgb");
        using var client = new OpenRgbClient(options.Host, options.Port, "DeckOS efekt: " + name);
        var frameTime = Stopwatch.StartNew();
        var slowLogged = false;
        var frames = 0;
        var statTime = Stopwatch.StartNew();
        logger.LogDebug("{Device}: yazılım efekti çizici başladı", name);
        try
        {
            while (!ct.IsCancellationRequested && Animated(name) && _client is { Connected: true })
            {
                var device = _devices.FirstOrDefault(d => d.Name == name);
                if (device is null || !_states!.TryGetValue(name, out var s))
                {
                    break;
                }

                frameTime.Restart();
                client.UpdateLeds(device.Index, Frame(device, s, EffectTime()));
                // Gidiş-dönüş: OpenRGB bu bağlantının isteklerini sırayla işler; yanıt gelince kare cihaza yazılmıştır.
                client.GetControllerCount();
                var spent = frameTime.Elapsed;
                frames++;
                if (statTime.Elapsed > TimeSpan.FromSeconds(20))
                {
                    logger.LogDebug("{Device}: {Fps:F1} kare/sn çiziliyor (kare {Ms:F1} ms)", name, frames / statTime.Elapsed.TotalSeconds, spent.TotalMilliseconds);
                    frames = 0;
                    statTime.Restart();
                }
                if (spent > TimeSpan.FromMilliseconds(200) && !slowLogged)
                {
                    slowLogged = true;
                    logger.LogInformation("{Device}: bir efekt karesi {Ms:F0} ms sürüyor (cihaz yavaş)", name, spent.TotalMilliseconds);
                }

                // En fazla ~25 kare/sn; cihaz daha yavaşsa beklemeden sıradakine geçer.
                // ~50 kare/sn. OpenRGB cihaza kendi hızında yazar (anakart ~5,6/sn, RAM ~4/sn — LED sayısından bağımsız,
                // ölçüldü) ve arada gelen kareleri atlar: veriyoluna ek yük yok. Sık göndermenin faydası: cihaz her
                // yazışta en güncel kareyi alır, adımlar eşit aralıklı olur (seyrek gönderince donar gibi görünüyordu).
                var rest = TimeSpan.FromMilliseconds(20) - spent;
                if (rest > TimeSpan.Zero)
                {
                    await Task.Delay(rest, ct);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger.LogInformation("{Device}: yazılım efekti durdu: {Message}", name, ex.Message);
        }

        // Efekt kapatıldıysa son karemiz yeni ayarın (ör. sabit renk) üstüne yazılmış olabilir: yeniden uygula.
        if (!ct.IsCancellationRequested && !Animated(name) && _client is { Connected: true })
        {
            await _gate.WaitAsync(CancellationToken.None);
            try
            {
                var device = _devices.FirstOrDefault(d => d.Name == name);
                if (device is not null && _states!.TryGetValue(name, out var s))
                {
                    Apply(device, s);
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug("{Device}: efekt sonrası uygulanamadı: {Message}", name, ex.Message);
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    /// <summary>
    /// Bir karenin LED renkleri: Lian Li fanlarıyla aynı formül (LightEffects) ve aynı saat (EffectTime) — cihazlar
    /// senkron. Konum, cihazın bölgesi içindeki sıradır (her ARGB çıkışı baştan başlar).
    /// </summary>
    private Color[] Frame(Device device, LightState s, double t)
    {
        TryParseHex(s.Color, out var r, out var g, out var b);
        var scale = s.Brightness / 100.0;
        var phase = Phase(s.Effect, t);
        var colors = new Color[device.Leds.Length];
        var led = 0;
        var zones = device.Zones.Length > 0 ? device.Zones.Select(z => (int)z.LedCount).ToArray() : [colors.Length];
        foreach (var count in zones)
        {
            for (var i = 0; i < count && led < colors.Length; i++, led++)
            {
                var c = LightEffects.Color(s.Effect, r, g, b, scale, i, phase);
                colors[led] = new Color((byte)Math.Clamp(c.R, 0, 255), (byte)Math.Clamp(c.G, 0, 255), (byte)Math.Clamp(c.B, 0, 255));
            }
        }

        return colors;
    }

    /// <summary>Efektin evresi (0–1): ortak saat × hız / dönüş süresi.</summary>
    private double Phase(string effect, double t)
    {
        var turns = t * _speed / LightEffects.PeriodSeconds(effect);
        return turns - Math.Floor(turns);
    }

    /// <summary>
    /// Efekt saati (saniye): Lian Li ana alıcısının RGB saati varsa o (fanlar karelerini ondan seçer: hepsi aynı
    /// anda aynı renkte), yoksa sunucunun kendi saati.
    /// </summary>
    private double EffectTime()
    {
        foreach (var source in _externals)
        {
            if (source.EffectClockSeconds is { } seconds)
            {
                return seconds;
            }
        }

        return _effectClock.Elapsed.TotalSeconds;
    }

    private static int ModeColorCount(Mode mode) =>
        mode.Colors.Length > 0 ? mode.Colors.Length : (int)Math.Max(1, mode.ColorMin);

    private LightState StateOf(Device device)
    {
        _states ??= new Dictionary<string, LightState>();
        if (!_states.TryGetValue(device.Name, out var s))
        {
            s = new LightState();
            _states[device.Name] = s;
        }

        return s;
    }

    private bool Visible(Device d)
    {
        var exclude = settings.Get<RgbOptions>("rgb").ExcludeDevices;
        return d.Leds.Length > 0 && !exclude.Any(x => d.Name.Contains(x, StringComparison.OrdinalIgnoreCase));
    }

    private static Mode? FindMode(Device device, string[] names)
    {
        foreach (var name in names)
        {
            var mode = device.Modes.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
            if (mode is not null)
            {
                return mode;
            }
        }

        return null;
    }

    private static bool UsesColor(Mode mode) =>
        (mode.ColorMode == ColorMode.ModeSpecific && mode.ColorMax > 0) || mode.ColorMode == ColorMode.PerLed;

    // ------------------------------------------------------------------ bağlantı

    /// <summary>Sensörler açılana kadar (en fazla 60 sn) bekle; bkz. sınıf açıklaması.</summary>
    private async Task WaitForSensorsAsync(CancellationToken ct)
    {
        try
        {
            await hardware.WhenReady.WaitAsync(TimeSpan.FromSeconds(60), ct);
        }
        catch (TimeoutException)
        {
            logger.LogWarning("Sensörler 60 sn'de hazır olmadı; OpenRGB yine de başlatılıyor");
        }
    }

    private bool TryConnect(RgbOptions options)
    {
        try
        {
            _client?.Dispose();
            _client = new OpenRgbClient(options.Host, options.Port, "DeckOS");
            _devices = _client.GetAllControllerData();
            _reason = null;
            return true;
        }
        catch (Exception ex)
        {
            _client?.Dispose();
            _client = null;
            _devices = [];
            _restored.Clear();
            _reason = "OpenRGB çalışmıyor";
            logger.LogDebug("OpenRGB'ye bağlanılamadı: {Message}", ex.Message);
            return false;
        }
    }

    private async Task RefreshDevicesAsync()
    {
        await _gate.WaitAsync();
        try
        {
            _devices = _client!.GetAllControllerData();
        }
        catch (Exception ex)
        {
            logger.LogInformation("OpenRGB bağlantısı koptu: {Message}", ex.Message);
            _client?.Dispose();
            _client = null;
            _devices = [];
            _restored.Clear();
            _reason = "OpenRGB bağlantısı koptu";
        }
        finally
        {
            _gate.Release();
        }
    }

    private void StartOpenRgb(RgbOptions options)
    {
        var exe = FindOpenRgb(options);
        if (exe is null)
        {
            _reason = "OpenRGB bulunamadı";
            logger.LogWarning("OpenRGB bulunamadı (tools\\openrgb, kurulum klasörü, Program Files). settings.json → rgb.openRgbPath");
            return;
        }

        try
        {
            // 127.0.0.1: SDK sunucusu ağa açılmaz (güvenlik duvarı sorusu da çıkmaz). --localconfig: ayarlar exe'nin yanında.
            _startedProcess = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = $"--server --server-host 127.0.0.1 --server-port {options.Port.ToString(CultureInfo.InvariantCulture)} --noautoconnect --localconfig",
                WorkingDirectory = Path.GetDirectoryName(exe)!,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            _reason = "OpenRGB başlatılıyor";
            logger.LogInformation("OpenRGB arka planda başlatıldı: {Exe}", exe);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _reason = "OpenRGB başlatılamadı";
            logger.LogWarning("OpenRGB başlatılamadı: {Message}", ex.Message);
        }
    }

    private static string? FindOpenRgb(RgbOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.OpenRgbPath))
        {
            var configured = Environment.ExpandEnvironmentVariables(options.OpenRgbPath);
            return File.Exists(configured) ? configured : null;
        }

        // Kurulum: {app}\openrgb\...\OpenRGB.exe; geliştirme: depo kökü\tools\openrgb\...\OpenRGB.exe
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            foreach (var sub in new[] { "openrgb", Path.Combine("tools", "openrgb") })
            {
                var folder = Path.Combine(dir.FullName, sub);
                if (Directory.Exists(folder)
                    && Directory.EnumerateFiles(folder, "OpenRGB.exe", SearchOption.AllDirectories).FirstOrDefault() is { } found)
                {
                    return found;
                }
            }
        }

        var programFiles = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenRGB", "OpenRGB.exe");
        return File.Exists(programFiles) ? programFiles : null;
    }

    private async Task SetDisconnected(string reason)
    {
        await _gate.WaitAsync();
        try
        {
            _client?.Dispose();
            _client = null;
            _devices = [];
            _restored.Clear();
            _reason = reason;
        }
        finally
        {
            _gate.Release();
        }

        Publish();
    }

    private void Publish()
    {
        var visible = _devices.Where(Visible).ToArray();

        var devices = visible.Select(d =>
        {
            var s = StateOf(d);
            var effects = d.Modes.Where(m => !NonEffectModes.Contains(m.Name))
                .Select(m => new RgbEffect(m.Name, 1, UsesColor(m)))
                .Prepend(new RgbEffect("static", 1, true))
                .Concat(HasDirect(d) ? SoftwareEffects.Select(e => new RgbEffect(e.Key, 1, e.Value)) : [])
                .ToArray();
            return new RgbDevice(d.Index, d.Name, d.Type.ToString(), d.Leds.Length, s.On, s.Color, s.Brightness, s.Effect, effects, s.Linked);
        }).ToList();

        // Lian Li gibi OpenRGB dışı ışıklar: yalnız sabit + yazılım efektleri (fan animasyonu kendisi oynatır).
        var externals = ExternalLights().Where(x => VisibleName(x.Light.Name)).Select(x => x.Light).ToList();
        var softwareOnly = SoftwareEffects.Select(e => new RgbEffect(e.Key, 1, e.Value)).Prepend(new RgbEffect("static", 1, true)).ToArray();
        foreach (var light in externals)
        {
            var s = StateOf(light.Name);
            devices.Add(new RgbDevice(-1, light.Name, light.Type, light.Leds, s.On, s.Color, s.Brightness, s.Effect, softwareOnly, s.Linked));
        }

        // Tüm cihazların efektlerinin birleşimi: en çok cihazın desteklediği önce.
        var union = visible
            .SelectMany(d => d.Modes.Where(m => !NonEffectModes.Contains(m.Name)))
            .GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new RgbEffect(g.First().Name, g.Count(), g.Any(UsesColor)))
            .Concat(SoftwareEffects
                .Select(e => new RgbEffect(e.Key, visible.Count(HasDirect) + externals.Count, e.Value))
                .Where(e => e.Devices > 0))
            .OrderByDescending(e => e.Devices)
            .ThenBy(e => e.Name, StringComparer.Ordinal)
            .Prepend(new RgbEffect("static", visible.Length + externals.Count, true))
            .ToArray();

        var connected = _client is { Connected: true } || externals.Count > 0;
        var first = devices.FirstOrDefault();
        bus.PublishState(Topic, new RgbSnapshot(
            connected,
            connected ? null : _reason,
            devices.Any(d => d.On),
            first?.Color ?? "#ffffff",
            first?.Brightness ?? 100,
            first?.Effect ?? "static",
            union,
            devices,
            // Ayarlardan kapatılan (excludeDevices) ışıklı cihazlar: ayar ekranı yeniden açabilsin diye.
            _devices.Where(d => d.Leds.Length > 0 && !Visible(d)).Select(d => d.Name)
                .Concat(ExternalLights().Where(x => !VisibleName(x.Light.Name)).Select(x => x.Light.Name))
                .ToArray(),
            _speed));
    }

    private static bool TryParseHex(string hex, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        var h = hex.TrimStart('#');
        if (h.Length != 6 || !int.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
        {
            return false;
        }

        r = (byte)(value >> 16);
        g = (byte)(value >> 8);
        b = (byte)value;
        return true;
    }

    private static async Task Delay(TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delay, ct);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Bir cihazın kayıtlı ışık durumu (state.json → "rgb" → cihaz adı).</summary>
    public sealed class LightState
    {
        public bool On { get; set; } = true;

        public string Color { get; set; } = "#ffffff";

        public int Brightness { get; set; } = 100;

        public string Effect { get; set; } = "static";

        /// <summary>"Tümü" komutlarını izlesin mi (kilit). Kapalıysa yalnız kendisi seçilince değişir.</summary>
        public bool Linked { get; set; } = true;
    }
}
