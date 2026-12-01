using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PcCompanion.Core.Hardware;
using PcCompanion.Core.Messaging;
using PcCompanion.Hardware.Fans;

namespace PcCompanion.Hardware.Sensors;

/// <summary>
/// LibreHardwareMonitor'ı tek bir döngüde okur ve iki topic yayınlar:
/// sensör listesi değişince <see cref="SensorTopics.Catalog"/>, her tick'te <see cref="SensorTopics.Values"/>.
/// LHM thread-safe değildir; <see cref="Computer"/> yalnızca bu döngüden kullanılır.
/// </summary>
public sealed class SensorService(
    IEventBus bus,
    IOptions<SensorOptions> options,
    FanService fans,
    ILogger<SensorService> logger) : BackgroundService, IHardwareReady
{
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <inheritdoc />
    public Task WhenReady => _ready.Task;

    private const int NetworkRefreshTicks = 30;

    private readonly List<ISensor> _sensors = [];
    private readonly HashSet<string> _failedHardware = [];
    private HashSet<string>? _activeNicIds;
    private int _rev;
    private long _tickErrors;
    private long _ticks;
    private SensorDriver _driver = new("PawnIO", false);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var opt = options.Value;
        var computer = new Computer
        {
            IsCpuEnabled = opt.Cpu,
            IsGpuEnabled = opt.Gpu,
            IsMemoryEnabled = opt.Memory,
            IsMotherboardEnabled = opt.Motherboard,
            IsControllerEnabled = opt.Controller,
            IsNetworkEnabled = opt.Network,
            IsStorageEnabled = opt.Storage,
            IsPsuEnabled = opt.Psu,
            IsBatteryEnabled = opt.Battery,
        };

        try
        {
            _driver = new SensorDriver("PawnIO", CheckPawnIo());
            fans.SetDriverInstalled(_driver.Installed);
            if (!_driver.Installed)
            {
                logger.LogWarning(
                    "PawnIO sürücüsü kurulu değil: CPU sıcaklığı, saat, voltaj ve anakart fanları okunamaz " +
                    "(yönetici olarak çalışsa bile). Kurulum: https://pawnio.eu → PawnIO_setup.exe, " +
                    "ardından PcCompanion'ı yeniden başlatın.");
            }

            // Open() birkaç saniye sürebilir; host açılışını bekletmemek için thread pool'da.
            var sw = Stopwatch.StartNew();
            try
            {
                await Task.Run(computer.Open, stoppingToken);
            }
            finally
            {
                // Hata olsa da bekleyenler takılı kalmasın.
                _ready.TrySetResult();
            }

            logger.LogInformation("LibreHardwareMonitor açıldı: {Count} donanım, {Ms} ms ({Names})",
                computer.Hardware.Count, sw.ElapsedMilliseconds,
                string.Join(", ", computer.Hardware.Where(h => h.HardwareType != HardwareType.Network).Select(h => h.Name)));

            var interval = TimeSpan.FromMilliseconds(Math.Max(250, opt.IntervalMs));
            using var timer = new PeriodicTimer(interval);
            do
            {
                Tick(computer);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal kapanış.
        }
        finally
        {
            // Elle ayarlanmış fanlar sunucu kapalıyken düşük devirde kalmasın.
            fans.RestoreAll(_sensors);
            computer.Close();
        }
    }

    private void Tick(Computer computer)
    {
        try
        {
            if (options.Value.ActiveNetworkOnly && _ticks++ % NetworkRefreshTicks == 0)
            {
                _activeNicIds = ActiveNicIdentifiers();
            }

            foreach (var hardware in computer.Hardware)
            {
                if (IsIncluded(hardware))
                {
                    UpdateHardware(hardware);
                }
            }

            var current = new List<ISensor>(_sensors.Count);
            foreach (var hardware in computer.Hardware)
            {
                if (IsIncluded(hardware))
                {
                    CollectSensors(hardware, current);
                }
            }

            if (!SameSensors(current))
            {
                _sensors.Clear();
                _sensors.AddRange(current);
                _rev++;
                bus.PublishState(SensorTopics.Catalog, BuildCatalog(computer));
                logger.LogInformation("Sensör kataloğu güncellendi: rev {Rev}, {Count} sensör", _rev, _sensors.Count);
            }

            var values = new double?[_sensors.Count];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = Normalize(_sensors[i].Value);
            }

            bus.PublishState(SensorTopics.Values, new SensorValues(_rev, values));

            // Fan komutları LHM ile aynı iş parçacığında uygulanır.
            fans.OnTick(_sensors);
        }
        catch (Exception ex)
        {
            // İlk hata ve sonra her 60'ıncı: log'u boğmadan görünür kalsın.
            if (_tickErrors++ % 60 == 0)
            {
                logger.LogWarning(ex, "Sensör okuma hatası (toplam {Count})", _tickErrors);
            }
        }
    }

    private bool IsIncluded(IHardware hardware) =>
        hardware.HardwareType != HardwareType.Network
        || _activeNicIds is null
        || _activeNicIds.Contains(Uri.UnescapeDataString(hardware.Identifier.ToString()));

    /// <summary>LHM ağ kartı kimliği "/nic/{GUID}"; .NET'teki <see cref="NetworkInterface.Id"/> ile aynı GUID.</summary>
    private static HashSet<string> ActiveNicIdentifiers()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up
                || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            {
                continue;
            }

            foreach (var address in nic.GetIPProperties().UnicastAddresses)
            {
                if (address.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    ids.Add("/nic/" + nic.Id);
                    break;
                }
            }
        }

        return ids;
    }

    private void UpdateHardware(IHardware hardware)
    {
        try
        {
            hardware.Update();
        }
        catch (Exception ex)
        {
            var id = hardware.Identifier.ToString();
            if (_failedHardware.Add(id))
            {
                logger.LogWarning(ex, "{Hardware} ({Id}) güncellenemedi; bu donanım atlanıyor", hardware.Name, id);
            }
        }

        foreach (var sub in hardware.SubHardware)
        {
            UpdateHardware(sub);
        }
    }

    private static void CollectSensors(IHardware hardware, List<ISensor> into)
    {
        into.AddRange(hardware.Sensors);
        foreach (var sub in hardware.SubHardware)
        {
            CollectSensors(sub, into);
        }
    }

    /// <summary>Referans karşılaştırması: LHM aynı sensör için aynı nesneyi korur.</summary>
    private bool SameSensors(List<ISensor> current)
    {
        if (current.Count != _sensors.Count)
        {
            return false;
        }

        for (var i = 0; i < current.Count; i++)
        {
            if (!ReferenceEquals(current[i], _sensors[i]))
            {
                return false;
            }
        }

        return true;
    }

    private SensorCatalog BuildCatalog(Computer computer)
    {
        var hardware = new List<HardwareDescriptor>();
        foreach (var hw in computer.Hardware)
        {
            if (IsIncluded(hw))
            {
                AddHardware(hw, parent: null, hardware);
            }
        }

        var sensors = new SensorDescriptor[_sensors.Count];
        for (var i = 0; i < sensors.Length; i++)
        {
            var s = _sensors[i];
            var type = s.SensorType.ToString();
            sensors[i] = new SensorDescriptor(
                s.Identifier.ToString(),
                s.Hardware.Identifier.ToString(),
                s.Name,
                type,
                UnitOf(type));
        }

        return new SensorCatalog(_rev, hardware, sensors, _driver);
    }

    private bool CheckPawnIo()
    {
        try
        {
            return LibreHardwareMonitor.PawnIo.PawnIo.IsInstalled;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "PawnIO durumu okunamadı");
            return false;
        }
    }

    private static void AddHardware(IHardware hw, string? parent, List<HardwareDescriptor> into)
    {
        var id = hw.Identifier.ToString();
        into.Add(new HardwareDescriptor(id, hw.Name, hw.HardwareType.ToString(), parent));
        foreach (var sub in hw.SubHardware)
        {
            AddHardware(sub, id, into);
        }
    }

    private static double? Normalize(float? value)
    {
        if (value is not { } v || float.IsNaN(v) || float.IsInfinity(v))
        {
            return null;
        }

        return Math.Round(v, 2);
    }

    // Enum adı üzerinden: LHM sürümleri arasında enum üyeleri değişse de derleme kırılmaz.
    private static string UnitOf(string sensorType) => sensorType switch
    {
        "Voltage" => "V",
        "Current" => "A",
        "Power" => "W",
        "Clock" => "MHz",
        "Temperature" => "°C",
        "Load" or "Control" or "Level" or "Humidity" => "%",
        "Frequency" => "Hz",
        "Fan" => "RPM",
        "Flow" => "L/h",
        "Data" => "GB",
        "SmallData" => "MB",
        "Throughput" => "B/s",
        "TimeSpan" => "s",
        "Energy" => "mWh",
        "Noise" => "dBA",
        "Conductivity" => "µS/cm",
        _ => "",
    };
}
