using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using DeckOS.Core.Hardware;
using DeckOS.Core.Lighting;
using DeckOS.Core.Settings;
using DeckOS.Hardware.Fans;

namespace DeckOS.Hardware.LianLi;

/// <summary>settings.json → "lianli".</summary>
public sealed class LianLiOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>L-Connect 3 alıcıyı tutuyorsa onu kapat (WinUSB aygıtı tek programa açılır).</summary>
    public bool TakeOver { get; set; } = true;

    /// <summary>Yeni gruplar için ısı kaynağı: "cpu", "gpu" ya da "both" (ikisinin yükseği).</summary>
    public string DefaultSource { get; set; } = "both";

    /// <summary>LCD fanların ekran parlaklığı (0–100). 0 = ekranlar kapalı.</summary>
    public int LcdBrightness { get; set; } = 100;
}

/// <summary>
/// Lian Li kablosuz fanlarını (L-Connect yerine) yönetir: her saniye grupları ve devirleri okur, hız gönderir ve
/// fanların beklediği saat senkronunu yayınlar. Gruplar "fans" topic'ine "lianli" grubu olarak eklenir.
///
/// Mod: "curve" (CPU / GPU / ikisinin sıcaklığına göre eğri) ya da "manual" (elle %).
/// Anakart fanlarıyla aynı aşırı ısı koruması: CPU ya da GPU koruma eşiğindeyse %100.
/// Kaydedilen seçimler state.json → "lianli" (fan grubunun MAC adresine göre).
/// Tüm USB işi tek iş parçacığında, sırayla yapılır.
/// </summary>
public sealed class LianLiFanService(
    FanService fans,
    ISettingsStore settings,
    IStateStore state,
    IAppTakeover takeover,
    ILogger<LianLiFanService> logger) : BackgroundService, IExternalLights
{
    // ------------------------------------------------------------------ ışıklar (IExternalLights)

    private readonly Dictionary<string, LightTarget> _lightTargets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PreparedLight> _prepared = new(StringComparer.Ordinal);
    private IReadOnlyList<ExternalLight> _lights = [];

    public IReadOnlyList<ExternalLight> Lights => _lights;

    public event Action? Changed;

    public void Apply(string name, bool on, string color, int brightness, string effect, double speed)
    {
        lock (_lightTargets)
        {
            _lightTargets[name] = new LightTarget(on, color, Math.Clamp(brightness, 0, 100), effect, Math.Clamp(speed, 0.25, 4));
        }

        _wake.Set(); // döngüyü bekletme: hemen yükle
    }

    /// <summary>Ana alıcının RGB saati (saniye): fanların animasyon saati. Okunamadıysa null.</summary>
    public double? EffectClockSeconds
    {
        get
        {
            var (ticks, sampled) = _clock;
            return sampled is null ? null : (ticks + sampled.Elapsed.TotalMilliseconds / 0.625) * 0.000625;
        }
    }

    private readonly AutoResetEvent _wake = new(false);
    private (uint Ticks, Stopwatch? Sampled) _clock;
    private DateTime _nextClockLog = DateTime.MinValue;

    private sealed record LightTarget(bool On, string Color, int Brightness, string Effect, double Speed);

    private sealed record PreparedLight(LightTarget Target, string DeviceId, List<byte[]> Packets, byte[] EffectIndex)
    {
        public DateTime LastSent { get; set; } = DateTime.MinValue;

        public int Attempts { get; set; }
    }

    private static string LightName(LianLiProtocol.Device device, int index) =>
        $"Lian Li G{index + 1} · {device.Model}" + (device.FanCount > 1 ? $" ×{device.FanCount}" : "");

    private const string StateKey = "lianli";
    private static readonly string[] LConnectProcesses = ["L-Connect 3"];
    private static readonly (double Temp, double Percent)[] CpuCurve = [(40, 30), (55, 40), (65, 55), (75, 75), (82, 100)];
    private static readonly (double Temp, double Percent)[] GpuCurve = [(45, 30), (60, 45), (70, 65), (78, 85), (84, 100)];

    private readonly Lock _lock = new();
    private Dictionary<string, GroupSetting> _settings = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<FanItem> _items = [];
    private string? _reason = "Başlatılıyor";
    private WinUsbDevice? _tx;
    private WinUsbDevice? _rx;
    private byte[]? _masterMac;
    private byte _masterChannel = 8;
    private List<LianLiProtocol.Device> _groups = [];
    private string? _lastError;

    /// <summary>Kontrol edilemiyorsa nedeni (L-Connect açık, alıcı yok...).</summary>
    public string? Reason => _reason;

    public bool Owns(string fanId) => fanId.StartsWith("lianli/", StringComparison.Ordinal);

    public void SetManual(string fanId, int percent) => Update(fanId, s =>
    {
        s.Mode = "manual";
        s.Percent = Math.Clamp(percent, 0, 100);
    });

    public void SetAuto(string fanId) => Update(fanId, s => s.Mode = "curve");

    public bool SetSource(string fanId, string source)
    {
        if (source is not ("cpu" or "gpu" or "both"))
        {
            return false;
        }

        Update(fanId, s =>
        {
            s.Mode = "curve";
            s.Source = source;
        });
        return true;
    }

    /// <summary>Hazır ayar (Sessiz/Dengeli...): tüm Lian Li grupları o yüzdeye.</summary>
    public void SetAllManual(int percent)
    {
        foreach (var item in _items)
        {
            SetManual(item.Id, percent);
        }
    }

    public void SetAllAuto()
    {
        foreach (var item in _items)
        {
            SetAuto(item.Id);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _settings = state.Get<Dictionary<string, GroupSetting>>(StateKey)
                    ?? new Dictionary<string, GroupSetting>(StringComparer.OrdinalIgnoreCase);
        fans.ExternalFans = () => _items;
        fans.ExternalReason = () => _reason;
        await Task.Run(() => Loop(stoppingToken), stoppingToken).ConfigureAwait(false);
    }

    private void Loop(CancellationToken ct)
    {
        var tick = Stopwatch.StartNew();
        while (!ct.IsCancellationRequested)
        {
            tick.Restart();
            var options = settings.Get<LianLiOptions>("lianli");
            if (!options.Enabled)
            {
                Close();
                _reason = "Lian Li kontrolü ayarlarda kapalı";
                _items = [];
                if (_lights.Count > 0)
                {
                    _groups = [];
                    _lights = [];
                    Changed?.Invoke();
                }
                Sleep(TimeSpan.FromSeconds(5), ct);
                continue;
            }

            try
            {
                if (_tx is null || _rx is null)
                {
                    if (!TryOpen(options))
                    {
                        Sleep(TimeSpan.FromSeconds(5), ct);
                        continue;
                    }
                }

                _masterMac ??= FindMaster();
                if (_masterMac is null)
                {
                    _reason = "Lian Li ana alıcısı yanıt vermiyor";
                    Sleep(TimeSpan.FromSeconds(5), ct);
                    continue;
                }

                Poll();
                LianLiProtocol.SendFrame(_tx!, _masterChannel, 0xFF, LianLiProtocol.ClockFrame(_masterMac));
                ReadClock();
                Drive();
                UploadLights();
                ApplyLcd(options);
                _reason = null;
                _lastError = null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (ex.Message != _lastError)
                {
                    _lastError = ex.Message;
                    logger.LogWarning("Lian Li: {Message}", ex.Message);
                }

                _reason = "Lian Li alıcısıyla iletişim koptu";
                Close();
            }

            var rest = TimeSpan.FromSeconds(1) - tick.Elapsed;
            if (rest > TimeSpan.Zero)
            {
                WaitHandle.WaitAny([ct.WaitHandle, _wake], rest);
            }
        }

        Shutdown();
    }

    // ------------------------------------------------------------------ bağlantı

    private bool TryOpen(LianLiOptions options)
    {
        try
        {
            _rx = WinUsbDevice.Open(LianLiProtocol.InterfaceGuid, LianLiProtocol.RxProductId);
            _tx = WinUsbDevice.Open(LianLiProtocol.InterfaceGuid, LianLiProtocol.TxProductId);
            _rx.Drain();
            _tx.Drain();
            logger.LogInformation("Lian Li kablosuz alıcıları açıldı");
            _recoveries = 0;
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            Close();
            _reason = "L-Connect alıcıyı kullanıyor";
            if (options.TakeOver && StopLConnect())
            {
                logger.LogInformation("Lian Li: alıcıyı kullanan L-Connect kapatıldı (ayar: lianli.takeOver)");
            }

            return false;
        }
        catch (Exception ex)
        {
            Close();
            _reason = "Lian Li USB alıcısı bulunamadı (takılı mı?)";
            if (ex.Message != _lastError)
            {
                _lastError = ex.Message;
                logger.LogDebug("Lian Li alıcısı açılamadı: {Message}", ex.Message);
            }

            TryRecoverUsb();
            return false;
        }
    }

    private DateTime _nextRecovery = DateTime.MinValue;
    private int _recoveries;

    /// <summary>
    /// Alıcı yokken Windows'ta "Bağlantı Noktası Sıfırlanamadı" hatalı tanınmamış USB aygıtı varsa (açılışta hub'da
    /// takılan Lian Li alıcısı) onu yeniden başlatır. En fazla 2 dakikada bir, oturum başına 3 kez.
    /// </summary>
    private void TryRecoverUsb()
    {
        if (_recoveries >= 3 || DateTime.UtcNow < _nextRecovery)
        {
            return;
        }

        _nextRecovery = DateTime.UtcNow.AddMinutes(2);
        try
        {
            foreach (var id in UsbRecovery.FailedUnknownDevices())
            {
                _recoveries++;
                var ok = UsbRecovery.Restart(id);
                logger.LogInformation("Lian Li alıcısı aranırken takılı USB aygıtı yeniden başlatıldı: {Id} ({Result})",
                    id, ok ? "başarılı" : "başarısız");
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or DllNotFoundException)
        {
            logger.LogDebug("USB aygıtı yeniden başlatılamadı: {Message}", ex.Message);
        }
    }

    /// <summary>Alıcıyı tutan L-Connect'i kapatır; DeckOS kapanınca (ayar açıksa) geri açılır.</summary>
    private bool StopLConnect() => takeover.StopProcesses(LConnectProcesses, "ayar: lianli.takeOver") > 0;

    /// <summary>Ana alıcının MAC'i: önce kanal 8 (üreticinin varsayılanı), sonra 1..39.</summary>
    private byte[]? FindMaster()
    {
        foreach (var channel in new byte[] { 8 }.Concat(Enumerable.Range(1, 39).Select(c => (byte)c).Where(c => c != 8)))
        {
            _tx!.Write(LianLiProtocol.GetMacCommand(channel));
            if (LianLiProtocol.ParseMasterMac(_tx.ReadPacket(500)) is { } mac)
            {
                _masterChannel = channel;
                logger.LogInformation("Lian Li ana alıcı {Mac}, kanal {Channel}", Convert.ToHexString(mac), channel);
                return mac;
            }
        }

        return null;
    }

    /// <summary>Ana alıcının RGB saatini okur (yazılım efektleri bu saatle çizilir; bkz. EffectClockSeconds).</summary>
    private void ReadClock()
    {
        _tx!.Write(LianLiProtocol.GetMacCommand(_masterChannel));
        if (LianLiProtocol.ParseClock(_tx.ReadPacket(300), _masterMac!) is { } ticks && ticks != 0)
        {
            // Teşhis: saat beklenen hızda ilerliyor mu (geri sarma = efektlerde donma).
            if (_clock.Sampled is { } prev && DateTime.UtcNow >= _nextClockLog)
            {
                _nextClockLog = DateTime.UtcNow.AddSeconds(20);
                var expected = _clock.Ticks + prev.Elapsed.TotalMilliseconds / 0.625;
                logger.LogDebug("Lian Li saat: okunan {Ticks}, beklenen {Expected:F0}, fark {Diff:F0} ms",
                    ticks, expected, (ticks - expected) * 0.625);
            }

            _clock = (ticks, Stopwatch.StartNew());
        }
    }

    /// <summary>Grup başına art arda kaç turdur görünmediği: kısa kayıplarda listeden düşmesin.</summary>
    private readonly Dictionary<string, int> _missing = new(StringComparer.Ordinal);

    private int _badReads;

    /// <summary>
    /// Bağlı fan gruplarını okur. Alıcının yanıtı bazen yarım ya da eski bir yanıtın devamı geliyor (grup sayısı
    /// 4 → 0 → 1 → 4 zıplıyordu, ışıklar listede açılıp kapanıyordu). Bu yüzden: okumadan önce eski paketler atılır,
    /// eksik yanıt yok sayılır, bir grup ancak 5 tur üst üste görünmezse listeden çıkar.
    /// </summary>
    private void Poll()
    {
        _rx!.Drain();
        _rx.Write(LianLiProtocol.GetDevCommand(1));
        var data = _rx.ReadUntilQuiet(300, 50, 26 * 512);
        var (all, complete) = LianLiProtocol.ParseDevicesChecked(data);
        if (!complete)
        {
            if (++_badReads >= 10)
            {
                _badReads = 0;
                throw new IOException("Lian Li alıcısı cihaz listesini art arda eksik gönderdi");
            }

            return; // önceki liste geçerli kalır
        }

        _badReads = 0;
        var fresh = all.Where(d => !d.IsMaster && d.MasterMac.AsSpan().SequenceEqual(_masterMac)).ToList();

        // Sıra sabit kalsın (G1..G4 adları değişmesin): önce bilinen gruplar eski sırayla, sonra yeniler.
        var merged = new List<LianLiProtocol.Device>();
        foreach (var old in _groups)
        {
            var now = fresh.FirstOrDefault(d => d.Id == old.Id);
            if (now is not null)
            {
                _missing.Remove(old.Id);
                merged.Add(now);
            }
            else if ((_missing[old.Id] = _missing.GetValueOrDefault(old.Id) + 1) < 5)
            {
                merged.Add(old); // geçici kayıp: son bilinen hâliyle kalsın
            }
            else
            {
                _missing.Remove(old.Id);
            }
        }

        merged.AddRange(fresh.Where(d => merged.All(m => m.Id != d.Id)));

        var changed = merged.Count != _groups.Count
                      || merged.Where((g, i) => g.Id != _groups[i].Id || g.FanCount != _groups[i].FanCount).Any();
        _groups = merged;
        if (changed)
        {
            logger.LogInformation("Lian Li: {Count} fan grubu ({Fans} fan)", merged.Count, merged.Sum(g => g.FanCount));
            _lights = merged.Select((g, i) => new ExternalLight(LightName(g, i), "Fan", LianLiProtocol.LedsPerFan(g) * g.FanCount)).ToList();
            Changed?.Invoke();
        }
    }

    // ------------------------------------------------------------------ hız

    private void Drive()
    {
        var options = settings.Get<LianLiOptions>("lianli");
        var fanOptions = settings.Get<FanOptions>("fans");
        var failsafe = fans.FailsafeActive;
        var items = new List<FanItem>(_groups.Count);

        for (var i = 0; i < _groups.Count; i++)
        {
            var device = _groups[i];
            var s = SettingFor(device.Id, options);
            var min = Math.Max(device.MinDutyPercent, fanOptions.MinPercent);
            var percent = failsafe ? 100
                : s.Mode == "manual" ? Math.Clamp(s.Percent, min, 100)
                : Math.Max(min, CurvePercent(s.Source));

            var frame = LianLiProtocol.PwmFrame(device, _masterMac!, _masterChannel, (byte)(i + 1),
                LianLiProtocol.ToPwm(device, percent));
            Thread.Sleep(5); // farklı hedefe giden çerçeveler arasında üreticinin hava boşluğu
            LianLiProtocol.SendFrame(_tx!, LianLiProtocol.TrafficChannel(device.Channel, _masterChannel), device.RxType, frame);

            var spinning = device.Rpm.Take(Math.Min(device.FanCount, 4)).Where(r => r > 0).ToArray();
            var reported = device.Pwm.Length > 0 ? Math.Round(device.Pwm[0] * 100 / 255.0) : (double?)null;
            items.Add(new FanItem(
                "lianli/" + device.Id,
                $"G{i + 1} · {device.Model}" + (device.FanCount > 1 ? $" ×{device.FanCount}" : ""),
                spinning.Length > 0 ? Math.Round(spinning.Average()) : 0,
                reported,
                failsafe ? "failsafe" : s.Mode == "manual" ? "manual" : "curve",
                s.Mode == "manual" ? Math.Clamp(s.Percent, min, 100) : null,
                min,
                false,
                "lianli",
                s.Source));
        }

        _items = items;
    }

    // ------------------------------------------------------------------ LCD ekranlar

    private LianLiLcd? _lcd;

    /// <summary>LCD parlaklığı (ayar değişince ya da LCD takılınca). Hata fan/ışık döngüsünü durdurmaz.</summary>
    private void ApplyLcd(LianLiOptions options)
    {
        try
        {
            (_lcd ??= new LianLiLcd(logger)).Apply(options.LcdBrightness);
        }
        catch (Exception ex)
        {
            logger.LogDebug("Lian Li LCD: {Message}", ex.Message);
        }
    }

    // ------------------------------------------------------------------ ışık yükleme

    /// <summary>
    /// İstenen ışığı fan bildirene kadar yükler. Fan GetDev kaydında oynattığı efektin kimliğini bildirir:
    /// bizimkiyle aynıysa iş bitmiştir; değilse (yükleme kaybolduysa ya da fan uykudan uyanıp kendi gökkuşağına
    /// döndüyse) en fazla 5 sn'de bir yeniden gönderilir. Tur başına tek cihaz: fan hızları gecikmesin.
    /// </summary>
    private void UploadLights()
    {
        Dictionary<string, LightTarget> targets;
        lock (_lightTargets)
        {
            targets = new Dictionary<string, LightTarget>(_lightTargets, StringComparer.Ordinal);
        }

        for (var i = 0; i < _groups.Count; i++)
        {
            var device = _groups[i];
            var name = LightName(device, i);
            if (!targets.TryGetValue(name, out var target) || device.MbLightSync)
            {
                continue;
            }

            if (!_prepared.TryGetValue(name, out var prepared) || prepared.Target != target || prepared.DeviceId != device.Id)
            {
                var (frames, interval) = LightFrames(device, target);
                var (packets, effect) = LianLiProtocol.RgbUpload(device, _masterMac!, frames, interval);
                prepared = new PreparedLight(target, device.Id, packets, effect);
                _prepared[name] = prepared;
            }

            if (device.EffectIndex.AsSpan().SequenceEqual(prepared.EffectIndex))
            {
                if (prepared.Attempts > 0)
                {
                    logger.LogInformation("Lian Li ışık onaylandı: {Name} ({Attempts} denemede)", name, prepared.Attempts);
                }

                prepared.Attempts = 0;
                continue; // fan bunu oynatıyor
            }

            if (DateTime.UtcNow - prepared.LastSent < TimeSpan.FromSeconds(5))
            {
                continue;
            }

            var channel = LianLiProtocol.TrafficChannel(device.Channel, _masterChannel);
            Thread.Sleep(5);
            for (var p = 0; p < prepared.Packets.Count; p++)
            {
                // Başlık iki kez: kaybolursa veri paketleri boşa gider.
                var repeats = p == 0 ? 2 : 1;
                for (var r = 0; r < repeats; r++)
                {
                    LianLiProtocol.SendFrame(_tx!, channel, device.RxType, prepared.Packets[p]);
                    if (r + 1 < repeats)
                    {
                        Thread.Sleep(2);
                    }
                }
            }

            Thread.Sleep(10); // RGB çerçevesinden sonra üreticinin hava boşluğu
            prepared.LastSent = DateTime.UtcNow;
            if (++prepared.Attempts == 1 || prepared.Attempts % 10 == 0)
            {
                logger.LogInformation("Lian Li ışık yüklendi: {Name} ({Effect}, {Packets} paket, deneme {Attempt})",
                    name, target.On ? target.Effect : "kapalı", prepared.Packets.Count, prepared.Attempts);
            }

            // sıradaki cihaz (hepsi bu turda: değişiklik hemen görünsün)
        }
    }

    /// <summary>
    /// Fanın döngüde oynatacağı kareler ve kare süresi (0,625 ms tikinin yüzde biri). Renkler OpenRGB cihazlarıyla
    /// aynı formülden (LightEffects) gelir; kare süresi animasyonun toplam süresi tam efektin dönüş süresine
    /// (hızla ölçeklenmiş) oturacak şekilde kesirli hesaplanır. Fan kareyi ana alıcının saatinden seçtiği için
    /// RgbService de aynı saatle çizer ve tüm cihazlar aynı anda aynı renkte olur.
    /// </summary>
    private static (List<byte[]> Frames, uint IntervalHundredths) LightFrames(LianLiProtocol.Device device, LightTarget t)
    {
        var perFan = LianLiProtocol.LedsPerFan(device);
        var leds = perFan * device.FanCount;
        var (r, g, b) = ParseColor(t.Color);
        var k = t.Brightness / 100.0;

        byte[] Frame(double phase, string effect)
        {
            var frame = new byte[leds * 3];
            for (var i = 0; i < leds; i++)
            {
                // Her fan kendi halkasında döner: konum fan içindeki sıra, tur = halkanın LED sayısı (dikişsiz).
                var c = LightEffects.Color(effect, r, g, b, k, i % perFan, phase, perFan);
                frame[i * 3] = (byte)Math.Clamp(c.R, 0, 255);
                frame[i * 3 + 1] = (byte)Math.Clamp(c.G, 0, 255);
                frame[i * 3 + 2] = (byte)Math.Clamp(c.B, 0, 255);
            }

            return frame;
        }

        if (!t.On)
        {
            return ([new byte[leds * 3]], 5000 * 160); // kapalı: siyah
        }

        // Kare sayısı: gökkuşağı/dalgada her 3 kare tam bir LED kayar (3 kare önceyle eşleşir, iyi sıkışır).
        var count = t.Effect switch
        {
            "sw:rainbow" or "sw:wave" => perFan * 3,
            "sw:breathing" => 100,
            "sw:spectrum" => 240,
            _ => 1,
        };
        if (count == 1)
        {
            return ([Frame(0, "static")], 5000 * 160);
        }

        var frames = new List<byte[]>(count);
        for (var f = 0; f < count; f++)
        {
            frames.Add(Frame((double)f / count, t.Effect));
        }

        var periodMs = LightEffects.PeriodSeconds(t.Effect) * 1000 / t.Speed;
        return (frames, (uint)Math.Round(periodMs * 160 / count));
    }

    private static (double R, double G, double B) ParseColor(string hex)
    {
        var h = hex.TrimStart('#');
        return h.Length == 6 && int.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out var v)
            ? (v >> 16 & 0xFF, v >> 8 & 0xFF, v & 0xFF)
            : (255, 255, 255);
    }

    private int CurvePercent(string source)
    {
        var cpu = fans.CpuTemp is { } c ? Interpolate(CpuCurve, c) : 70;
        var gpu = fans.GpuTemp is { } g ? Interpolate(GpuCurve, g) : 70;
        return source switch
        {
            "cpu" => cpu,
            "gpu" => gpu,
            _ => Math.Max(cpu, gpu),
        };
    }

    private static int Interpolate((double Temp, double Percent)[] curve, double temp)
    {
        if (temp <= curve[0].Temp) return (int)curve[0].Percent;
        for (var i = 1; i < curve.Length; i++)
        {
            if (temp <= curve[i].Temp)
            {
                var (t0, p0) = curve[i - 1];
                var (t1, p1) = curve[i];
                return (int)Math.Round(p0 + (p1 - p0) * (temp - t0) / (t1 - t0));
            }
        }

        return 100;
    }

    // ------------------------------------------------------------------ ayarlar

    private GroupSetting SettingFor(string id, LianLiOptions options)
    {
        lock (_lock)
        {
            if (!_settings.TryGetValue(id, out var s))
            {
                s = new GroupSetting { Source = options.DefaultSource is "cpu" or "gpu" ? options.DefaultSource : "both" };
                _settings[id] = s;
            }

            return s;
        }
    }

    private void Update(string fanId, Action<GroupSetting> change)
    {
        var id = fanId["lianli/".Length..];
        lock (_lock)
        {
            change(SettingFor(id, settings.Get<LianLiOptions>("lianli")));
            state.Set(StateKey, _settings);
        }
    }

    // ------------------------------------------------------------------ kapanış

    /// <summary>Kapanışta fanları güvenli bir orta hızda bırak (sonra kendi varsayılanlarına dönerler).</summary>
    private void Shutdown()
    {
        if (_tx is not null && _masterMac is not null)
        {
            var percent = Math.Clamp(settings.Get<FanOptions>("fans").ShutdownPercent, 50, 100);
            try
            {
                for (var i = 0; i < _groups.Count; i++)
                {
                    var device = _groups[i];
                    Thread.Sleep(5);
                    LianLiProtocol.SendFrame(_tx, LianLiProtocol.TrafficChannel(device.Channel, _masterChannel), device.RxType,
                        LianLiProtocol.PwmFrame(device, _masterMac, _masterChannel, (byte)(i + 1), LianLiProtocol.ToPwm(device, percent)));
                }

                logger.LogInformation("Lian Li fanları %{Percent}'de bırakıldı", percent);
            }
            catch (Exception ex)
            {
                logger.LogWarning("Lian Li fanları kapanışta ayarlanamadı: {Message}", ex.Message);
            }
        }

        Close();
    }

    private void Close()
    {
        _tx?.Dispose();
        _rx?.Dispose();
        _tx = null;
        _rx = null;
        _masterMac = null;
    }

    private static void Sleep(TimeSpan delay, CancellationToken ct) => ct.WaitHandle.WaitOne(delay);

    /// <summary>Bir fan grubunun kayıtlı seçimi.</summary>
    public sealed class GroupSetting
    {
        /// <summary>"curve" ya da "manual".</summary>
        public string Mode { get; set; } = "curve";

        /// <summary>Eğri kaynağı: "cpu", "gpu", "both".</summary>
        public string Source { get; set; } = "both";

        /// <summary>Elle ayarlanan yüzde.</summary>
        public int Percent { get; set; } = 50;
    }
}
