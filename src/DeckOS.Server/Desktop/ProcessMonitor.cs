using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using DeckOS.Core.Commands;
using DeckOS.Core.Messaging;
using DeckOS.Core.Settings;
using DeckOS.Server.Hub;

namespace DeckOS.Server.Desktop;

/// <summary>config/settings.json → "processes".</summary>
public sealed class ProcessOptions
{
    /// <summary>İşlemler widget'ında satıra dokununca "Görevi sonlandır" sorulsun.</summary>
    public bool AllowKill { get; set; } = true;

    /// <summary>Listede gösterilmeyecek programlar (exe adı ya da görünen adın bir parçası).</summary>
    public List<string> Hidden { get; set; } = [];
}

/// <param name="Key">Grubun kimliği (exe yolunun özeti): ikon adresi ve sonlandırma komutu bunu kullanır.</param>
/// <param name="Count">Gruptaki işlem sayısı (Chrome'un 30 işlemi tek satır).</param>
/// <param name="Cpu">Görev Yöneticisi gibi: tüm çekirdeklerin yüzdesi.</param>
/// <param name="Ram">Özel çalışma kümesi (Görev Yöneticisi "Bellek" sütunu), MB.</param>
/// <param name="Gpu">En çok kullandığı GPU motorunun yüzdesi (Görev Yöneticisi "GPU" sütunu); ölçülemiyorsa null.</param>
public sealed record ProcessItem(string Key, string Name, int Count, double Cpu, long Ram, double? Gpu, string? Icon, bool Kill);

/// <param name="Ram">Kullanılan bellek, MB.</param>
/// <param name="RamTotal">Toplam bellek, MB.</param>
public sealed record ProcessSnapshot(double Cpu, long Ram, long RamTotal, double? Gpu, int Cores, bool AllowKill, IReadOnlyList<ProcessItem> Items);

/// <summary>
/// "processes" topic'i: bu bilgisayarda çalışan programlar, CPU / RAM / GPU kullanımlarıyla.
/// Yalnız bir istemci widget'ı gösterirken (topic'e abone) 2 saniyede bir ölçer; kimse bakmıyorsa hiç çalışmaz.
///  - Aynı programın işlemleri (ve kendi klasöründen başlattığı yardımcıları) tek satırda toplanır.
///  - Arka plandaki Windows hizmetleri ve sistem işlemleri gösterilmez: yalnız kullanıcının oturumundaki programlar,
///    Windows klasöründekilerden de yalnız penceresi açık olanlar (ör. Gezgin).
/// </summary>
public sealed partial class ProcessMonitor(
    IEventBus bus,
    ConnectionManager connections,
    ISettingsStore settings,
    ILogger<ProcessMonitor> logger) : BackgroundService
{
    public const string Topic = "processes";

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    /// <summary>Windows klasöründe olup penceresi olsa da gösterilmeyenler (kabuk parçaları).</summary>
    private static readonly HashSet<string> ShellNoise = new(StringComparer.OrdinalIgnoreCase)
    {
        "ApplicationFrameHost.exe", "TextInputHost.exe", "ShellExperienceHost.exe", "StartMenuExperienceHost.exe",
        "SearchHost.exe", "SearchApp.exe", "LockApp.exe", "SystemSettingsBroker.exe", "ShellHost.exe", "dwm.exe",
        "csrss.exe", "winlogon.exe", "sihost.exe", "ctfmon.exe", "conhost.exe", "Widgets.exe", "WidgetService.exe",
    };

    private static readonly string WindowsDir =
        Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";

    private readonly Dictionary<(int Pid, long Created), string?> _paths = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, AppInfo> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _keyToPath = new(StringComparer.Ordinal);
    private readonly Lock _keyLock = new();
    private readonly GpuSampler _gpu = new();
    private readonly int _session = Process.GetCurrentProcess().SessionId;
    private readonly int _self = Environment.ProcessId;

    private Dictionary<(int Pid, long Created), long> _lastCpu = [];
    private long _lastTicks;
    private (ulong Idle, ulong Busy)? _lastSystem;

    /// <summary>Son ölçümdeki gruplar: sonlandırma komutu hangi işlemleri kapatacağını buradan bilir.</summary>
    private volatile IReadOnlyDictionary<string, Group> _groups = new Dictionary<string, Group>();

    public string? PathOf(string key)
    {
        lock (_keyLock)
        {
            return _keyToPath.TryGetValue(key, out var path) ? path : null;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Kimse bakmazken saniyede bir yalnız "abone var mı" denetlenir.
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var next = 0L;
        var failures = 0;
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            if (!connections.HasSubscriber(Topic))
            {
                _lastTicks = 0;
                continue;
            }

            if (Environment.TickCount64 < next)
            {
                continue;
            }

            next = Environment.TickCount64 + (long)Interval.TotalMilliseconds - 100;
            try
            {
                if (Sample() is { } snapshot)
                {
                    bus.PublishState(Topic, snapshot);
                }

                failures = 0;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or ExternalException)
            {
                if (failures++ == 0)
                {
                    logger.LogWarning("İşlem listesi okunamadı: {Message}", ex.Message);
                }
            }
        }
    }

    // ---------------------------------------------------------------- ölçüm

    private ProcessSnapshot? Sample()
    {
        var options = settings.Get<ProcessOptions>("processes");
        var now = Stopwatch.GetTimestamp();
        var processes = Native.ReadProcesses();
        var gpu = _gpu.Sample();
        var windows = Native.VisiblewindowPids();
        var system = Native.SystemTimes();
        var memory = Native.Memory();

        var cpuNow = new Dictionary<(int, long), long>(processes.Count);
        foreach (var p in processes)
        {
            cpuNow[(p.Pid, p.Created)] = p.CpuTime;
        }

        // İlk ölçüm: fark hesaplanacak önceki değer yok, yalnız kaydet.
        var first = _lastTicks == 0;
        var elapsed100Ns = first ? 0 : (now - _lastTicks) * 10_000_000.0 / Stopwatch.Frequency;
        var previous = _lastCpu;
        _lastCpu = cpuNow;
        _lastTicks = now;

        double totalCpu = 0;
        if (_lastSystem is { } last)
        {
            var idle = system.Idle - last.Idle;
            var busy = system.Busy - last.Busy;
            totalCpu = busy + idle > 0 ? Math.Clamp(busy * 100.0 / (busy + idle), 0, 100) : 0;
        }

        _lastSystem = system;
        if (first)
        {
            return null;
        }

        var cores = Environment.ProcessorCount;
        var byPid = processes.ToDictionary(p => p.Pid);
        var alive = new HashSet<(int, long)>();
        var groups = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in processes)
        {
            if (p.Pid <= 4 || p.Session != _session)
            {
                continue;
            }

            alive.Add((p.Pid, p.Created));
            var path = PathFor(p);
            if (path is null)
            {
                continue; // korumalı işlem: yolu okunamıyor
            }

            var root = RootPath(p, path, byPid);
            if (!groups.TryGetValue(root, out var group))
            {
                group = new Group(root);
                groups[root] = group;
            }

            group.Pids.Add((p.Pid, p.Created));
            group.Ram += p.PrivateWorkingSet;
            if (previous.TryGetValue((p.Pid, p.Created), out var before) && elapsed100Ns > 0)
            {
                group.Cpu += Math.Max(0, p.CpuTime - before) * 100.0 / (elapsed100Ns * cores);
            }

            if (gpu is not null && gpu.PerPid.TryGetValue(p.Pid, out var g))
            {
                group.Gpu = Math.Max(group.Gpu, g);
            }

            if (windows.Contains(p.Pid))
            {
                group.HasWindow = true;
            }

            if (p.Pid == _self)
            {
                group.Protected = true;
            }
        }

        foreach (var key in _paths.Keys.Where(k => !alive.Contains(k)).ToList())
        {
            _paths.Remove(key);
        }

        var hidden = options.Hidden.Where(h => !string.IsNullOrWhiteSpace(h)).ToArray();
        var items = new List<ProcessItem>();
        var shown = new Dictionary<string, Group>(StringComparer.Ordinal);
        foreach (var group in groups.Values)
        {
            var file = Path.GetFileName(group.Path);
            var info = Info(group.Path);
            // Windows parçaları (Windows klasörü, işletim sistemi bileşenleri, Microsoft'un yerleşik Mağaza uygulamaları)
            // yalnız açık bir penceresi varsa görünür: ör. Gezgin, Hesap Makinesi.
            if (ShellNoise.Contains(file) || (info.System && !group.HasWindow))
            {
                continue;
            }

            var name = info.Name;
            if (hidden.Any(h => file.Contains(h, StringComparison.OrdinalIgnoreCase) || name.Contains(h, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var key = KeyOf(group.Path);
            shown[key] = group;
            items.Add(new ProcessItem(
                key,
                name,
                group.Pids.Count,
                Math.Round(Math.Min(group.Cpu, 100), 1),
                group.Ram / (1024 * 1024),
                gpu is null ? null : Math.Round(Math.Min(group.Gpu, 100), 1),
                "/api/processes/icon/" + key,
                options.AllowKill && !group.Protected));
        }

        _groups = shown;
        items.Sort((a, b) => b.Cpu != a.Cpu ? b.Cpu.CompareTo(a.Cpu) : b.Ram.CompareTo(a.Ram));
        return new ProcessSnapshot(
            Math.Round(totalCpu, 1),
            (long)((memory.Total - memory.Available) / (1024 * 1024)),
            (long)(memory.Total / (1024 * 1024)),
            gpu is null ? null : Math.Round(Math.Min(gpu.Total, 100), 1),
            cores,
            options.AllowKill,
            items);
    }

    private string? PathFor(Native.ProcessEntry p)
    {
        if (!_paths.TryGetValue((p.Pid, p.Created), out var path))
        {
            path = Native.ImagePath(p.Pid);
            _paths[(p.Pid, p.Created)] = path;
        }

        return path;
    }

    /// <summary>
    /// Görev Yöneticisi'ndeki gibi: bir programın kendi klasöründen (ya da alt klasöründen) başlattığı yardımcılar
    /// (ör. Steam → steamwebhelper) üst programın satırına eklenir. Windows klasöründeki üstler (Gezgin) sayılmaz.
    /// </summary>
    private string RootPath(Native.ProcessEntry p, string path, Dictionary<int, Native.ProcessEntry> byPid)
    {
        var root = path;
        var current = p;
        for (var depth = 0; depth < 8; depth++)
        {
            if (!byPid.TryGetValue(current.Parent, out var parent) || parent.Created > current.Created ||
                parent.Session != _session || PathFor(parent) is not { } parentPath)
            {
                break;
            }

            if (string.Equals(parentPath, root, StringComparison.OrdinalIgnoreCase))
            {
                current = parent;
                continue;
            }

            var dir = Path.GetDirectoryName(parentPath);
            if (dir is null || dir.Count(c => c == '\\') < 2 || parentPath.StartsWith(WindowsDir, StringComparison.OrdinalIgnoreCase) ||
                !root.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            root = parentPath;
            current = parent;
        }

        return root;
    }

    /// <summary>Görünen ad ve "Windows'un parçası mı". Exe başına bir kez okunur.</summary>
    private AppInfo Info(string path) => _names.GetOrAdd(path, static path =>
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var system = path.StartsWith(WindowsDir, StringComparison.OrdinalIgnoreCase) ||
                     path.Contains("\\Common Files\\microsoft shared\\", StringComparison.OrdinalIgnoreCase);
        var package = PackageInfo.Find(path);
        if (package is not null)
        {
            // Microsoft'un Windows'la gelen uygulamaları (Hesap Makinesi, Xbox, Telefon Bağlantısı...).
            system |= package.Value.Folder.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ||
                      package.Value.Folder.StartsWith("MicrosoftWindows.", StringComparison.OrdinalIgnoreCase);
        }

        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            system |= info.ProductName?.Contains("Windows® Operating System", StringComparison.OrdinalIgnoreCase) == true ||
                      info.ProductName?.Contains("Windows(R) Operating System", StringComparison.OrdinalIgnoreCase) == true;
            var description = info.FileDescription?.Trim();
            if (!string.IsNullOrEmpty(description) && !description.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                name = description;
            }
            else if (!string.IsNullOrWhiteSpace(info.ProductName))
            {
                name = info.ProductName.Trim();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        // Mağaza uygulamasının adı paketten (ör. "WhatsApp.Root" yerine "WhatsApp").
        if (package?.DisplayName is { Length: > 0 } display)
        {
            name = display;
        }

        return new AppInfo(name, system);
    });

    private readonly record struct AppInfo(string Name, bool System);

    private string KeyOf(string path)
    {
        var key = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..16].ToLowerInvariant();
        lock (_keyLock)
        {
            _keyToPath[key] = path;
        }

        return key;
    }

    // ---------------------------------------------------------------- sonlandırma

    public CommandResult Kill(string key)
    {
        if (!settings.Get<ProcessOptions>("processes").AllowKill)
        {
            return CommandResult.Fail("forbidden", "Görevi sonlandırma ayarlardan kapalı.");
        }

        if (!_groups.TryGetValue(key, out var group))
        {
            return CommandResult.Fail("not_found", "Program artık çalışmıyor.");
        }

        if (group.Protected)
        {
            return CommandResult.Fail("forbidden", "Bu program kapatılamaz.");
        }

        var killed = 0;
        var errors = 0;
        foreach (var (pid, created) in group.Pids)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                // PID başka bir işleme geçmiş olabilir: başlangıç saati aynı mı.
                if (process.StartTime.ToFileTimeUtc() != created || Native.IsCritical(pid))
                {
                    continue;
                }

                process.Kill();
                killed++;
            }
            catch (ArgumentException)
            {
                // zaten kapanmış
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
            {
                errors++;
            }
        }

        var name = Info(group.Path).Name;
        logger.LogInformation("Görev sonlandırıldı: {Name} ({Killed} işlem{Errors})", name, killed, errors > 0 ? $", {errors} kapatılamadı" : "");
        return killed == 0 && errors > 0
            ? CommandResult.Fail("failed", name + " kapatılamadı (yetki yok).")
            : CommandResult.Success(new { name, killed });
    }

    private sealed class Group(string path)
    {
        public string Path { get; } = path;
        public List<(int Pid, long Created)> Pids { get; } = [];
        public double Cpu { get; set; }
        public long Ram { get; set; }
        public double Gpu { get; set; }
        public bool HasWindow { get; set; }
        public bool Protected { get; set; }
    }

}

/// <summary>"process." komutları: process.kill { key }.</summary>
public sealed class ProcessCommandHandler(ProcessMonitor monitor) : ICommandHandler
{
    public string Prefix => "process.";

    public ValueTask<CommandResult> HandleAsync(CommandRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(request.Action switch
        {
            "process.kill" when request.Args.ValueKind == System.Text.Json.JsonValueKind.Object &&
                                request.Args.TryGetProperty("key", out var key) && key.GetString() is { Length: > 0 } k
                => monitor.Kill(k),
            "process.kill" => CommandResult.Fail("bad_args", "key gerekli."),
            _ => CommandResult.Fail("unknown_action", $"Bilinmeyen komut: {request.Action}"),
        });
}
