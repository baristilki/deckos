using System.Collections.Concurrent;
using System.Security.Principal;
using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.Logging;
using PcCompanion.Core.Messaging;
using PcCompanion.Core.Settings;

namespace PcCompanion.Hardware.Fans;

/// <param name="Id">Kontrol sensörünün kimliği (ör. /lpc/nct6687dr/0/control/11).</param>
/// <param name="Percent">Başlığın şu anki görev oranı (%).</param>
/// <param name="Mode">
/// "auto" (BIOS eğrisi), "curve" (PcCompanion'ın sıcaklık eğrisi — BIOS'a geri bırakılamayan kartlarda),
/// "manual" (elle), "failsafe" (aşırı ısı: %100).
/// </param>
/// <param name="Target">Elle ayarlanan hedef; değilse null.</param>
/// <param name="Min">Bu başlık için izin verilen en düşük yüzde.</param>
/// <param name="Group">"board" (anakart başlığı), "gpu" (ekran kartı) ya da "lianli" (Lian Li kablosuz fan grubu).</param>
/// <param name="Source">Eğri modunda hangi sıcaklığı izlediği ("cpu", "gpu", "both"); seçilemiyorsa null.</param>
/// <param name="DefaultName">Kullanıcı ad verdiyse donanımın kendi adı (ayar ekranı gösterir); vermediyse null.</param>
public sealed record FanItem(
    string Id, string Name, double? Rpm, double? Percent, string Mode, int? Target, int Min, bool IsPump, string Group,
    string? Source = null, string? DefaultName = null);

/// <summary>"fans" topic'i.</summary>
/// <param name="Controllable">Yazma mümkün mü (yönetici + PawnIO). Değilse yalnız izleme.</param>
/// <param name="Reason">Kontrol edilemiyorsa nedeni.</param>
public sealed record FanSnapshot(
    bool Controllable,
    string? Reason,
    bool Failsafe,
    double? CpuTemperature,
    double? GpuTemperature,
    IReadOnlyList<FanItem> Fans,
    string? LianLiReason = null);

/// <summary>
/// Anakart fan başlıklarını (LHM SuperIO kontrolleri) yönetir.
///
/// Güvenlik:
///  - Başlık başına alt sınır (pompa %60, CPU %25, kasa %20; settings.json → "fans").
///  - CPU <see cref="FanOptions.FailsafeTemperature"/>'a ulaşınca yönettiğimiz fanlar %100, soğuyunca eski hale.
///  - Kapanışta BIOS'a geri bırakılır; bırakılamıyorsa güvenli bir orta değerde (%70) bırakılır.
///
/// BIOS'a geri bırakma: bazı kartlarda (MSI + NCT6687D) LHM'nin SetDefault'u etkisizdir, fan son değerde takılır.
/// Bunu ölçeriz: "Oto"dan 8 sn sonra değer değişmediyse o çip için yazılım eğrisine (CPU sıcaklığına göre) geçeriz.
///
/// LHM thread-safe olmadığından tüm yazma işlemleri SensorService döngüsünde (<see cref="OnTick"/>) yapılır;
/// komutlar kuyruğa girer, en geç bir tick (≈1 sn) içinde uygulanır. Denetleyici değeri kademeli uygular
/// (MSI "step up time": ≈%2/sn) ve yazılımla verilen değeri kendi eğrisine çekebildiği için her tick yeniden yazılır.
/// </summary>
public sealed class FanService(IEventBus bus, ISettingsStore settings, ILogger<FanService> logger)
{
    public const string Topic = "fans";

    private static readonly bool Elevated = IsElevated();
    private static readonly TimeSpan RestoreCheckDelay = TimeSpan.FromSeconds(8);

    // (°C, %) noktaları; aralar doğrusal. Kasa/CPU fanı ve pompa için.
    private static readonly (double Temp, double Percent)[] FanCurve = [(40, 30), (55, 40), (65, 55), (75, 75), (82, 100)];
    private static readonly (double Temp, double Percent)[] PumpCurve = [(40, 60), (60, 70), (70, 85), (80, 100)];
    private static readonly (double Temp, double Percent)[] GpuCurve = [(45, 30), (60, 45), (70, 65), (78, 85), (84, 100)];

    private readonly ConcurrentQueue<Action<IReadOnlyDictionary<string, ISensor>>> _requests = new();

    // Yalnız LHM iş parçacığında (OnTick) kullanılır.
    private readonly Dictionary<string, int> _targets = new(StringComparer.Ordinal);
    private readonly HashSet<string> _curve = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DateTimeOffset At, double Percent)> _restoreChecks = new(StringComparer.Ordinal);
    private readonly HashSet<string> _noRestoreHardware = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _misses = new(StringComparer.Ordinal);
    private bool _failsafe;
    private bool _gpuFailsafe;
    private bool _driverInstalled;
    private double? _cpuTemp;
    private double? _gpuTemp;

    /// <summary>Başka denetleyicilerin fanları (Lian Li): "fans" topic'ine eklenir.</summary>
    public Func<IReadOnlyList<FanItem>>? ExternalFans { get; set; }

    /// <summary>Lian Li kontrol edilemiyorsa nedeni (topic'te "lianLiReason").</summary>
    public Func<string?>? ExternalReason { get; set; }

    public double? CpuTemp => _cpuTemp;

    public double? GpuTemp => _gpuTemp;

    /// <summary>CPU ya da GPU aşırı ısı korumasında mı (diğer denetleyiciler de %100'e çıkar).</summary>
    public bool FailsafeActive => _failsafe || _gpuFailsafe;

    /// <summary>Sürücü durumunu bildirir (SensorService açılışta).</summary>
    public void SetDriverInstalled(bool installed) => _driverInstalled = installed;

    public string? NotControllableReason =>
        !Elevated ? "Sunucu yönetici olarak çalışmıyor"
        : !_driverInstalled ? "PawnIO sürücüsü kurulu değil"
        : !settings.Get<FanOptions>("fans").Enabled ? "Fan kontrolü ayarlarda kapalı"
        : null;

    // ------------------------------------------------------------------ komutlar (herhangi bir iş parçacığından)

    public void RequestSet(string controlId, int percent) => _requests.Enqueue(controls =>
    {
        if (controls.TryGetValue(controlId, out var sensor) && sensor.Control is not null)
        {
            SetManual(sensor, percent);
        }
    });

    public void RequestAuto(string controlId) => _requests.Enqueue(controls =>
    {
        if (controls.TryGetValue(controlId, out var sensor))
        {
            ReleaseToAuto(sensor);
        }
    });

    /// <summary>
    /// Hazır ayar: görünen kasa/CPU fanlarına aynı yüzde. Pompa (BIOS/eğri yönetir) ve ekran kartı
    /// (oyunda "Sessiz" GPU'yu ısıtmasın; kendi kaydırıcısıyla ayarlanır) hariç.
    /// </summary>
    public void RequestPreset(int percent) => _requests.Enqueue(controls =>
    {
        foreach (var sensor in VisibleControls(controls.Values).ToList())
        {
            if (!IsPump(sensor) && !IsGpu(sensor))
            {
                SetManual(sensor, percent);
            }
        }
    });

    public void RequestAllAuto() => _requests.Enqueue(controls =>
    {
        foreach (var id in _targets.Keys.ToList())
        {
            if (controls.TryGetValue(id, out var sensor))
            {
                ReleaseToAuto(sensor);
            }
        }
    });

    // ------------------------------------------------------------------ sensör döngüsünden

    /// <summary>SensorService her tick'te çağırır (LHM iş parçacığı).</summary>
    internal void OnTick(IReadOnlyList<ISensor> sensors)
    {
        var controls = new Dictionary<string, ISensor>(StringComparer.Ordinal);
        foreach (var s in sensors)
        {
            if (s.SensorType == SensorType.Control
                && (s.Hardware.HardwareType == HardwareType.SuperIO || IsGpu(s))
                && s.Control is not null)
            {
                controls[s.Identifier.ToString()] = s;
            }
        }

        _cpuTemp = CpuTemperature(sensors);
        _gpuTemp = GpuTemperature(sensors);
        var controllable = NotControllableReason is null;
        while (_requests.TryDequeue(out var request))
        {
            if (!controllable)
            {
                continue;
            }

            try
            {
                request(controls);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Fan ayarı uygulanamadı");
            }
        }

        if (controllable)
        {
            try
            {
                CheckRestores(controls);
                UpdateFailsafe();
                Drive(controls);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Fanlar güncellenemedi");
            }
        }

        bus.PublishState(Topic, Snapshot(controls, controllable));
    }

    /// <summary>
    /// Kapanışta: yönettiğimiz fanları BIOS'a geri bırak; bırakılamayan çipte %70'te bırak
    /// (sunucu kapalıyken ne düşük devirde ne de tam gürültüde takılı kalsın).
    /// </summary>
    internal void RestoreAll(IReadOnlyList<ISensor> sensors)
    {
        if (_targets.Count == 0 && _curve.Count == 0)
        {
            return;
        }

        var shutdownPercent = Math.Clamp(settings.Get<FanOptions>("fans").ShutdownPercent, 50, 100);
        foreach (var s in sensors)
        {
            var id = s.Identifier.ToString();
            if (s.SensorType != SensorType.Control || s.Control is null || !(_targets.ContainsKey(id) || _curve.Contains(id)))
            {
                continue;
            }

            try
            {
                if (_noRestoreHardware.Contains(s.Hardware.Identifier.ToString()))
                {
                    s.Control.SetSoftware(Math.Max(shutdownPercent, MinFor(s)));
                }
                else
                {
                    s.Control.SetDefault();
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "{Fan} kapanışta bırakılamadı", s.Name);
            }
        }

        logger.LogInformation("Fanlar bırakıldı (BIOS ya da %{Percent})", shutdownPercent);
        _targets.Clear();
        _curve.Clear();
    }

    // ------------------------------------------------------------------ durum geçişleri

    private void SetManual(ISensor sensor, int percent)
    {
        var id = sensor.Identifier.ToString();
        _curve.Remove(id);
        _restoreChecks.Remove(id);
        _targets[id] = Math.Clamp(percent, MinFor(sensor), 100);
        Write(sensor, _targets[id]);
    }

    /// <summary>BIOS'a geri bırakmayı dener; bu çipte işe yaramadığı biliniyorsa doğrudan yazılım eğrisine geçer.</summary>
    private void ReleaseToAuto(ISensor sensor)
    {
        var id = sensor.Identifier.ToString();
        var wasManual = _targets.TryGetValue(id, out var lastPercent);
        _targets.Remove(id);
        _misses.Remove(id);

        // Hiç elle ayarlanmamış fan zaten BIOS'ta: "takıldı mı" ölçümü yapılmaz (değer değişmemesi normal,
        // ölçülürse çip yanlışlıkla "geri bırakılamıyor" sayılır).
        if (!wasManual)
        {
            if (!_curve.Contains(id))
            {
                sensor.Control?.SetDefault();
            }

            return;
        }

        if (_noRestoreHardware.Contains(sensor.Hardware.Identifier.ToString()))
        {
            _curve.Add(id);
            return;
        }

        _curve.Remove(id);
        sensor.Control?.SetDefault();
        _restoreChecks[id] = (DateTimeOffset.UtcNow, lastPercent);
    }

    /// <summary>SetDefault'tan 8 sn sonra değer hâlâ eski elle ayarda mı? Öyleyse BIOS almamış: eğriye geç.</summary>
    private void CheckRestores(Dictionary<string, ISensor> controls)
    {
        foreach (var (id, check) in _restoreChecks.ToList())
        {
            if (DateTimeOffset.UtcNow - check.At < RestoreCheckDelay)
            {
                continue;
            }

            _restoreChecks.Remove(id);
            if (!controls.TryGetValue(id, out var sensor) || sensor.Value is not { } now)
            {
                continue;
            }

            if (Math.Abs(now - check.Percent) <= 3)
            {
                var hw = sensor.Hardware.Identifier.ToString();
                if (_noRestoreHardware.Add(hw))
                {
                    logger.LogWarning(
                        "{Chip}: BIOS fan kontrolüne geri bırakılamıyor (LHM sınırı). Bu çipteki fanlar 'Oto'da " +
                        "PcCompanion'ın sıcaklık eğrisiyle yönetilecek; bilgisayar yeniden başlayınca BIOS devralır.",
                        sensor.Hardware.Name);
                }

                _curve.Add(id);
            }
        }
    }

    /// <summary>İki ayrı koruma: CPU ısısı anakart fanlarını, GPU ısısı ekran kartı fanlarını %100'e çıkarır.</summary>
    private void UpdateFailsafe()
    {
        // Yönettiğimiz fan yoksa koruma gereksiz (BIOS kendi eğrisinde). Lian Li fanları hep bizde.
        if (_targets.Count == 0 && _curve.Count == 0 && (ExternalFans?.Invoke().Count ?? 0) == 0)
        {
            _failsafe = _gpuFailsafe = false;
            return;
        }

        var options = settings.Get<FanOptions>("fans");
        _failsafe = Hysteresis(_failsafe, _cpuTemp, options.FailsafeTemperature, options.FailsafeRelease, "CPU");
        _gpuFailsafe = Hysteresis(_gpuFailsafe, _gpuTemp, options.GpuFailsafeTemperature, options.GpuFailsafeRelease, "GPU");
    }

    private bool Hysteresis(bool active, double? temp, double on, double off, string source)
    {
        if (temp is not { } t)
        {
            return active;
        }

        if (!active && t >= on)
        {
            logger.LogWarning("AŞIRI ISI KORUMASI: {Source} {Temp} °C — ilgili fanlar %100", source, t);
            return true;
        }

        if (active && t < off)
        {
            logger.LogInformation("Aşırı ısı koruması kalktı: {Source} {Temp} °C", source, t);
            return false;
        }

        return active;
    }

    private bool InFailsafe(ISensor sensor) => IsGpu(sensor) ? _gpuFailsafe : _failsafe;

    /// <summary>
    /// Her tick: elle ayarlı fanlara hedefini, eğrideki fanlara sıcaklığa göre değeri yazar (koruma varsa %100).
    /// Denetleyici yazılımla verilen değeri geri çekebildiği için sürekli yazılır.
    /// </summary>
    private void Drive(Dictionary<string, ISensor> controls)
    {
        foreach (var (id, target) in _targets)
        {
            if (controls.TryGetValue(id, out var sensor))
            {
                Write(sensor, target);
                TrackMisses(sensor, InFailsafe(sensor) ? 100 : target);
            }
        }

        foreach (var id in _curve)
        {
            if (controls.TryGetValue(id, out var sensor))
            {
                Write(sensor, CurvePercent(sensor));
            }
        }
    }

    private void Write(ISensor sensor, int percent) =>
        sensor.Control?.SetSoftware(InFailsafe(sensor) ? 100 : Math.Clamp(percent, MinFor(sensor), 100));

    /// <summary>Değer uzun süre tutmazsa (BIOS "Smart Fan" ya da başka program yönetiyor) bir kez uyar.</summary>
    private void TrackMisses(ISensor sensor, int wanted)
    {
        var id = sensor.Identifier.ToString();
        if (sensor.Value is { } actual && Math.Abs(actual - wanted) > 10)
        {
            // Denetleyici ≈%2/sn ile kademeli uyguluyor: uyarı için ~45 sn bekle.
            var misses = _misses.GetValueOrDefault(id) + 1;
            _misses[id] = misses;
            if (misses == 45)
            {
                logger.LogWarning(
                    "{Fan}: %{Wanted} istendi ama denetleyici %{Actual} gösteriyor. BIOS 'Smart Fan' ya da MSI Center/" +
                    "L-Connect fanı yönetiyor olabilir.", sensor.Name, wanted, Math.Round(actual));
            }
        }
        else
        {
            _misses.Remove(id);
        }
    }

    /// <summary>Ekran kartı fanı GPU sıcaklığını, diğerleri CPU sıcaklığını izler.</summary>
    private int CurvePercent(ISensor sensor)
    {
        if ((IsGpu(sensor) ? _gpuTemp : _cpuTemp) is not { } temp)
        {
            return 70; // sıcaklık okunamıyorsa güvenli taraf
        }

        var curve = IsGpu(sensor) ? GpuCurve : IsPump(sensor) ? PumpCurve : FanCurve;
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

    // ------------------------------------------------------------------ yardımcılar

    private int MinFor(ISensor sensor)
    {
        var options = settings.Get<FanOptions>("fans");
        if (IsGpu(sensor)) return Math.Max(options.GpuMinPercent, options.MinPercent);
        if (IsPump(sensor)) return Math.Max(options.PumpMinPercent, options.MinPercent);
        if (sensor.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase)) return Math.Max(options.CpuMinPercent, options.MinPercent);
        return Math.Max(0, options.MinPercent);
    }

    private static bool IsPump(ISensor sensor) => sensor.Name.Contains("Pump", StringComparison.OrdinalIgnoreCase);

    private static bool IsGpu(ISensor sensor) =>
        sensor.Hardware.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;

    /// <summary>Kontrolün eşi olan fan (RPM) sensörü: .../control/N ↔ .../fan/N.</summary>
    private static ISensor? FanFor(ISensor control)
    {
        var id = control.Identifier.ToString().Replace("/control/", "/fan/", StringComparison.Ordinal);
        foreach (var s in control.Hardware.Sensors)
        {
            if (s.SensorType == SensorType.Fan && s.Identifier.ToString() == id)
            {
                return s;
            }
        }

        return null;
    }

    private IEnumerable<ISensor> VisibleControls(IEnumerable<ISensor> controls)
    {
        var showIdle = settings.Get<FanOptions>("fans").ShowIdleHeaders;
        // Ekran kartı fanları hep görünür: boştayken durmaları (0 RPM, "fan stop") normaldir.
        return controls.Where(c =>
        {
            var id = c.Identifier.ToString();
            return showIdle || IsGpu(c) || _targets.ContainsKey(id) || _curve.Contains(id) || FanFor(c)?.Value is > 0;
        });
    }

    private FanSnapshot Snapshot(Dictionary<string, ISensor> controls, bool controllable)
    {
        var items = new List<FanItem>();
        // Önce anakart başlıkları, sonra ekran kartı.
        foreach (var control in VisibleControls(controls.Values).OrderBy(c => IsGpu(c) ? 1 : 0).ThenBy(c => c.Index))
        {
            var id = control.Identifier.ToString();
            var fan = FanFor(control);
            var manual = _targets.TryGetValue(id, out var target);
            var curve = _curve.Contains(id);
            var mode = (manual || curve) && InFailsafe(control) ? "failsafe" : manual ? "manual" : curve ? "curve" : "auto";
            items.Add(new FanItem(
                id,
                control.Name,
                fan?.Value is { } rpm ? Math.Round(rpm) : null,
                control.Value is { } pct ? Math.Round(pct) : null,
                mode,
                manual ? target : null,
                MinFor(control),
                IsPump(control),
                IsGpu(control) ? "gpu" : "board"));
        }

        if (ExternalFans?.Invoke() is { } external)
        {
            items.AddRange(external);
        }

        // Kullanıcının verdiği adlar (settings.json → fans.names).
        var names = settings.Get<FanOptions>("fans").Names;
        if (names.Count > 0)
        {
            for (var i = 0; i < items.Count; i++)
            {
                if (names.TryGetValue(items[i].Id, out var custom) && !string.IsNullOrWhiteSpace(custom))
                {
                    items[i] = items[i] with { Name = custom.Trim(), DefaultName = items[i].Name };
                }
            }
        }

        return new FanSnapshot(controllable, controllable ? null : NotControllableReason, _failsafe || _gpuFailsafe,
            _cpuTemp is { } t ? Math.Round(t, 1) : null,
            _gpuTemp is { } g ? Math.Round(g, 1) : null,
            items,
            ExternalReason?.Invoke());
    }

    private static double? CpuTemperature(IReadOnlyList<ISensor> sensors)
    {
        ISensor? best = null;
        foreach (var s in sensors)
        {
            if (s.SensorType != SensorType.Temperature || s.Hardware.HardwareType != HardwareType.Cpu || s.Value is not > 0)
            {
                continue;
            }

            if (s.Name is "CPU Package" or "Core (Tctl/Tdie)")
            {
                return s.Value;
            }

            best ??= s;
        }

        return best?.Value;
    }

    /// <summary>Ekran kartlarının en sıcak "GPU Core" ısısı (birden fazla kart olabilir).</summary>
    private static double? GpuTemperature(IReadOnlyList<ISensor> sensors)
    {
        double? max = null;
        foreach (var s in sensors)
        {
            if (s.SensorType == SensorType.Temperature && IsGpu(s) && s.Name == "GPU Core" && s.Value is { } v && v > 0)
            {
                max = max is null ? v : Math.Max(max.Value, v);
            }
        }

        return max;
    }

    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
