using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenRGB.NET;
using PcCompanion.Core.Hardware;
using PcCompanion.Core.Messaging;
using PcCompanion.Core.Settings;

namespace PcCompanion.Lighting;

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
    IReadOnlyList<RgbEffect> Effects);

/// <summary>"rgb" topic'i. On/Color/Brightness/Effect: ilk cihazın durumu (geriye uyumluluk ve "Tümü" görünümü).</summary>
public sealed record RgbSnapshot(
    bool Connected,
    string? Reason,
    bool On,
    string Color,
    int Brightness,
    string Effect,
    IReadOnlyList<RgbEffect> Effects,
    IReadOnlyList<RgbDevice> Devices);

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
    ILogger<RgbService> logger) : BackgroundService
{
    public const string Topic = "rgb";
    private const string StateKey = "rgb";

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

    private readonly SemaphoreSlim _gate = new(1, 1);
    private OpenRgbClient? _client;
    private Process? _startedProcess;
    private Device[] _devices = [];
    private string? _reason = "Bağlanıyor";
    private Dictionary<string, LightState>? _states;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        _states = state.Get<Dictionary<string, LightState>>(StateKey) ?? new Dictionary<string, LightState>();
        var startAttempted = false;

        while (!stoppingToken.IsCancellationRequested)
        {
            var options = settings.Get<RgbOptions>("rgb");
            if (!options.Enabled)
            {
                await SetDisconnected("RGB ayarlarda kapalı");
                await Delay(TimeSpan.FromSeconds(10), stoppingToken);
                continue;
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

            Publish();
            await Delay(TimeSpan.FromSeconds(_client is { Connected: true } ? 15 : 3), stoppingToken);
            if (_client is { Connected: true })
            {
                await RefreshDevicesAsync();
            }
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
        if (s.Effect != "static" && FindMode(d, [s.Effect]) is { } mode && !UsesColor(mode))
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
    });

    public Task<string?> SetEffectAsync(string effect, string? device) => Run(device, (d, s) =>
    {
        if (string.Equals(effect, "static", StringComparison.OrdinalIgnoreCase))
        {
            s.Effect = "static";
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
    });

    public Task<string?> SetPowerAsync(bool? on, string? device)
    {
        // "Tümü"nde tersine çevirme: herhangi biri açıksa hepsini kapat, hepsi kapalıysa hepsini aç.
        bool? target = on;
        if (target is null && device is null)
        {
            target = !_devices.Any(d => Visible(d) && StateOf(d).On);
        }

        return Run(device, (_, s) =>
        {
            s.On = target ?? !s.On;
            return null;
        });
    }

    // ------------------------------------------------------------------ uygulama

    /// <summary>Hedef cihazların durumunu değiştirir, ışığa uygular, kaydeder ve yayınlar.</summary>
    private async Task<string?> Run(string? deviceName, Func<Device, LightState, string?> change)
    {
        await _gate.WaitAsync();
        try
        {
            if (_client is not { Connected: true })
            {
                return _reason ?? "OpenRGB'ye bağlı değil";
            }

            var targets = _devices.Where(d => Visible(d)
                                              && (deviceName is null || string.Equals(d.Name, deviceName, StringComparison.Ordinal)))
                .ToList();
            if (targets.Count == 0)
            {
                return deviceName is null ? "Kontrol edilecek ışıklı cihaz yok" : $"Cihaz bulunamadı: {deviceName}";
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
                client.UpdateMode(device.Index, off.Index, null, null, null);
            }
            else
            {
                SetDirect(device, new Color(0, 0, 0));
            }

            return;
        }

        if (s.Effect != "static" && FindMode(device, [s.Effect]) is { } mode)
        {
            // Mod kendi renklerini istiyorsa (ör. Nefes) seçili rengi ver; spektrum gibi modlar renk almaz.
            Color[]? colors = null;
            if (mode.ColorMode == ColorMode.ModeSpecific && mode.ColorMax > 0)
            {
                colors = Enumerable.Repeat(color, (int)Math.Max(1, mode.ColorMin)).ToArray();
            }

            client.UpdateMode(device.Index, mode.Index, null, null, colors);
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
            client.UpdateMode(device.Index, direct.Index, null, null,
                direct.ColorMode == ColorMode.ModeSpecific && direct.ColorMax > 0 ? [color] : null);
        }

        client.UpdateLeds(device.Index, Enumerable.Repeat(color, device.Leds.Length).ToArray());
    }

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
            _client = new OpenRgbClient(options.Host, options.Port, "PcCompanion");
            _devices = _client.GetAllControllerData();
            _reason = null;
            return true;
        }
        catch (Exception ex)
        {
            _client?.Dispose();
            _client = null;
            _devices = [];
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
                .ToArray();
            return new RgbDevice(d.Index, d.Name, d.Type.ToString(), d.Leds.Length, s.On, s.Color, s.Brightness, s.Effect, effects);
        }).ToArray();

        // Tüm cihazların efektlerinin birleşimi: en çok cihazın desteklediği önce.
        var union = visible
            .SelectMany(d => d.Modes.Where(m => !NonEffectModes.Contains(m.Name)))
            .GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new RgbEffect(g.First().Name, g.Count(), g.Any(UsesColor)))
            .OrderByDescending(e => e.Devices)
            .ThenBy(e => e.Name, StringComparer.Ordinal)
            .Prepend(new RgbEffect("static", visible.Length, true))
            .ToArray();

        var first = devices.FirstOrDefault();
        bus.PublishState(Topic, new RgbSnapshot(
            _client is { Connected: true },
            _client is { Connected: true } ? null : _reason,
            devices.Any(d => d.On),
            first?.Color ?? "#ffffff",
            first?.Brightness ?? 100,
            first?.Effect ?? "static",
            union,
            devices));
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
    }
}
