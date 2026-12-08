using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using DeckOS.Core.Messaging;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace DeckOS.Server.Desktop;

/// <summary>
/// "fps" topic'i: öndeki pencerenin (oyunun) saniyedeki kare sayısı.
/// Windows'un olay izleme sistemi (ETW) ile DXGI "Present" olayları sayılır (PresentMon / Xbox Game Bar ile aynı
/// kaynak). DirectX 10/11/12 oyunlarında çalışır; Vulkan / OpenGL oyunları bu olayları vermediği için ölçülemez.
/// Yönetici yetkisi ister (DeckOS zaten yönetici olarak çalışır). Yalnız bir cihaz FPS widget'ını gösterirken açılır.
/// </summary>
public sealed class FpsMonitor(IEventBus bus, ITopicWatchers watchers, ILogger<FpsMonitor> logger) : BackgroundService
{
    public const string Topic = "fps";

    private const string SessionName = "DeckOS-FPS";
    private const int PresentStartId = 42;
    private static readonly Guid DxgiProvider = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");

    private readonly ConcurrentDictionary<int, int> _presents = new();
    private TraceEventSession? _session;
    private Thread? _thread;
    private string? _error;
    private readonly Dictionary<int, string> _names = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var last = Stopwatch.StartNew();
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                var wanted = watchers.HasSubscriber(Topic);
                if (wanted && _session is null && _error is null)
                {
                    Start();
                }
                else if (!wanted && _session is not null)
                {
                    Stop();
                    _presents.Clear();
                }

                if (!wanted)
                {
                    continue;
                }

                var seconds = Math.Max(0.5, last.Elapsed.TotalSeconds);
                last.Restart();
                Publish(seconds);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            Stop();
        }
    }

    private void Publish(double seconds)
    {
        var counts = new Dictionary<int, int>();
        foreach (var pid in _presents.Keys.ToList())
        {
            if (_presents.TryRemove(pid, out var n))
            {
                counts[pid] = n;
            }
        }

        // Öndeki pencere kare üretiyorsa onu, değilse en çok kare üreten (ör. oyun ikinci ekranda) göster.
        var foreground = ForegroundPid();
        int? pid2 = counts.ContainsKey(foreground) ? foreground : counts.Count > 0 ? counts.MaxBy(kv => kv.Value).Key : null;
        if (pid2 is not { } target || counts[target] < 2)
        {
            bus.PublishState(Topic, new { fps = (double?)null, app = (string?)null, error = _error });
            return;
        }

        var fps = Math.Round(counts[target] / seconds, 0);
        bus.PublishState(Topic, new { fps = (double?)fps, app = NameOf(target), error = (string?)null });
    }

    private string? NameOf(int pid)
    {
        if (_names.TryGetValue(pid, out var known))
        {
            return known;
        }

        string? name = null;
        try
        {
            using var p = Process.GetProcessById(pid);
            var path = p.MainModule?.FileName;
            var description = path is null ? null : FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
            name = !string.IsNullOrWhiteSpace(description) && description.Length <= 40 ? description : p.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }

        if (_names.Count > 100)
        {
            _names.Clear();
        }

        _names[pid] = name ?? "Oyun";
        return _names[pid];
    }

    private void Start()
    {
        try
        {
            var session = new TraceEventSession(SessionName) { StopOnDispose = true };
            session.EnableProvider(DxgiProvider, TraceEventLevel.Informational);
            session.Source.AllEvents += OnEvent;
            _session = session;
            _thread = new Thread(() =>
            {
                try
                {
                    session.Source.Process();
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "FPS izleme durdu");
                }
            })
            { IsBackground = true, Name = "DeckOS FPS" };
            _thread.Start();
            logger.LogInformation("FPS ölçümü başladı");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or InvalidOperationException)
        {
            _error = "FPS ölçümü için DeckOS'un yönetici olarak çalışması gerekir.";
            logger.LogWarning("FPS ölçümü başlatılamadı: {Message}", ex.Message);
            Stop();
        }
    }

    private void OnEvent(TraceEvent e)
    {
        if (e.ProviderGuid == DxgiProvider && (int)e.ID == PresentStartId)
        {
            _presents.AddOrUpdate(e.ProcessID, 1, (_, n) => n + 1);
        }
    }

    private void Stop()
    {
        var session = _session;
        _session = null;
        if (session is null)
        {
            return;
        }

        try
        {
            session.Dispose();
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "FPS oturumu kapatılamadı");
        }

        _thread = null;
        logger.LogInformation("FPS ölçümü durdu");
    }

    private static int ForegroundPid()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
        {
            return -1;
        }

        GetWindowThreadProcessId(hwnd, out var pid);
        return (int)pid;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
}
