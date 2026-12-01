using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PcCompanion.Core.Settings;
using PcCompanion.Hardware.Fans;

namespace PcCompanion.Hardware.LianLi;

/// <summary>settings.json → "lianli".</summary>
public sealed class LianLiOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>L-Connect 3 alıcıyı tutuyorsa onu kapat (WinUSB aygıtı tek programa açılır).</summary>
    public bool TakeOver { get; set; } = true;

    /// <summary>Yeni gruplar için ısı kaynağı: "cpu", "gpu" ya da "both" (ikisinin yükseği).</summary>
    public string DefaultSource { get; set; } = "both";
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
    ILogger<LianLiFanService> logger) : BackgroundService
{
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
                Drive();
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
                Sleep(rest, ct);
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
            _reason = "Lian Li alıcısı bulunamadı";
            if (ex.Message != _lastError)
            {
                _lastError = ex.Message;
                logger.LogDebug("Lian Li alıcısı açılamadı: {Message}", ex.Message);
            }

            return false;
        }
    }

    private static bool StopLConnect()
    {
        var stopped = false;
        foreach (var name in LConnectProcesses)
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                try
                {
                    process.Kill();
                    stopped = true;
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }
                finally
                {
                    process.Dispose();
                }
            }
        }

        return stopped;
    }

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

    private void Poll()
    {
        _rx!.Write(LianLiProtocol.GetDevCommand(1));
        var data = _rx.ReadUntilQuiet(300, 30, 26 * 512);
        var all = LianLiProtocol.ParseDevices(data);
        if (all.Count == 0 && data.Length == 0)
        {
            throw new IOException("Lian Li alıcısı cihaz listesine yanıt vermedi");
        }

        var groups = all.Where(d => !d.IsMaster && d.MasterMac.AsSpan().SequenceEqual(_masterMac)).ToList();
        if (groups.Count != _groups.Count)
        {
            logger.LogInformation("Lian Li: {Count} fan grubu ({Fans} fan)", groups.Count, groups.Sum(g => g.FanCount));
        }

        _groups = groups;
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
