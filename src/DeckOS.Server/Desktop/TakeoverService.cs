using System.Diagnostics;
using System.Management;
using System.ServiceProcess;
using DeckOS.Core.Hardware;
using DeckOS.Core.Settings;
using DeckOS.Shortcuts;

namespace DeckOS.Server.Desktop;

/// <summary>config/settings.json → "takeover".</summary>
public sealed class TakeoverOptions
{
    /// <summary>DeckOS açıkken listedeki servisleri durdur, programları kapat.</summary>
    public bool Enabled { get; set; }

    /// <summary>DeckOS kapanınca durdurduklarını geri aç (Windows kapanırken açmaz).</summary>
    public bool RestoreOnExit { get; set; } = true;

    /// <summary>Windows servis adları (services.msc'deki "Hizmet adı").</summary>
    public List<string> Services { get; set; } = [];

    /// <summary>Süreç adları (.exe'siz).</summary>
    public List<string> Processes { get; set; } = [];
}

/// <summary>
/// Üretici RGB/fan yazılımlarını (MSI Center, Mystic Light, G HUB, L-Connect...) DeckOS açıkken durdurur,
/// kapanınca geri açar. Durdurulanlar state.json'a yazılır: sunucu çökse bile sonraki düzgün kapanışta
/// geri açılırlar. Servisler yalnız çalışıyorsa durdurulur; başlangıç türüne dokunulmaz (bilgisayar
/// yeniden başlarsa her şey kendi ayarıyla açılır).
/// </summary>
public sealed class TakeoverService(
    ISettingsStore settings,
    IStateStore state,
    SystemPower power,
    ShellLauncher launcher,
    ILogger<TakeoverService> logger) : BackgroundService, IAppTakeover
{
    private const string StateKey = "takeover";

    /// <summary>Kendiliğinden açılan program: kullanıcı başlatmış (explorer) ya da zamanlanmış görev (svchost).</summary>
    private static readonly HashSet<string> TopLevelParents = new(StringComparer.OrdinalIgnoreCase) { "explorer", "svchost" };

    private readonly object _gate = new();
    private readonly HashSet<string> _logged = new(StringComparer.OrdinalIgnoreCase);
    private Record _record = new();

    public sealed class Record
    {
        public List<string> Services { get; set; } = [];

        public List<App> Apps { get; set; } = [];
    }

    public sealed class App
    {
        public string Name { get; set; } = "";

        public string Path { get; set; } = "";

        public string Args { get; set; } = "";
    }

    /// <summary>Tepsi menüsü için: şu an durdurulmuş servis ve program sayısı.</summary>
    public (int Services, int Apps) Counts
    {
        get
        {
            lock (_gate)
            {
                return (_record.Services.Count, _record.Apps.Count);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        lock (_gate)
        {
            _record = state.Get<Record>(StateKey) ?? new Record();
        }

        if (_record.Services.Count + _record.Apps.Count > 0)
        {
            logger.LogInformation("Önceki çalışmadan durdurulmuş kayıt: {Services} servis, {Apps} program (kapanışta geri açılacak)",
                _record.Services.Count, _record.Apps.Count);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var options = settings.Get<TakeoverOptions>("takeover");
            if (options.Enabled)
            {
                try
                {
                    StopServices(options.Services);
                    StopProcesses(options.Processes, "takeover");
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Servis/program durdurma turu başarısız");
                }
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        var options = settings.Get<TakeoverOptions>("takeover");
        if (power.SessionEnding)
        {
            logger.LogInformation("Windows kapanıyor: durdurulan programlar yeniden açılmadı (açılışta kendileri başlar)");
            return;
        }

        if (!options.RestoreOnExit || power.Updating)
        {
            return;
        }

        Restore();
    }

    /// <summary>Durdurulan servisleri başlatır, kapatılan programları normal yetkiyle açar.</summary>
    private void Restore()
    {
        Record record;
        lock (_gate)
        {
            record = _record;
            _record = new Record();
        }

        if (record.Services.Count + record.Apps.Count == 0)
        {
            return;
        }

        // Ters sırada: bekçi servisler (ör. LConnectServiceWatcher) en son.
        foreach (var name in Enumerable.Reverse(record.Services))
        {
            try
            {
                using var service = new ServiceController(name);
                if (service.Status is ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending)
                {
                    service.Start();
                    logger.LogInformation("Servis geri açıldı: {Name}", name);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                logger.LogWarning("Servis açılamadı: {Name}: {Message}", name, ex.Message);
            }
        }

        foreach (var app in record.Apps)
        {
            if (Process.GetProcessesByName(app.Name).Length > 0)
            {
                continue; // servisi açılınca kendiliğinden geldi
            }

            try
            {
                launcher.Open(app.Path, app.Args, System.IO.Path.GetDirectoryName(app.Path));
                logger.LogInformation("Program geri açıldı: {Name}", app.Name);
            }
            catch (Exception ex)
            {
                logger.LogWarning("Program açılamadı: {Path}: {Message}", app.Path, ex.Message);
            }
        }

        state.Set(StateKey, new Record());
    }

    private void StopServices(IEnumerable<string> names)
    {
        foreach (var name in names)
        {
            try
            {
                using var service = new ServiceController(name);
                if (service.Status is not (ServiceControllerStatus.Running or ServiceControllerStatus.StartPending))
                {
                    continue;
                }

                Remember(r =>
                {
                    if (!r.Services.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        r.Services.Add(name);
                        return true;
                    }

                    return false;
                });
                service.Stop();
                service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(15));
                logger.LogInformation("Servis durduruldu: {Name}", name);
            }
            catch (InvalidOperationException ex) when (ex.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 1060 })
            {
                // Bu bilgisayarda yok.
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or System.ServiceProcess.TimeoutException)
            {
                if (_logged.Add("svc:" + name))
                {
                    logger.LogWarning("Servis durdurulamadı: {Name}: {Message}", name, ex.Message);
                }
            }
        }
    }

    public int StopProcesses(IEnumerable<string> names, string reason)
    {
        var targets = names.SelectMany(n => Process.GetProcessesByName(n)).ToList();
        if (targets.Count == 0)
        {
            return 0;
        }

        // Önce hepsinin komut satırını oku, sonra kapat: ebeveyn önce kapanırsa çocuk "kendi açılmış" sanılmasın.
        var infos = targets.Select(p => (Process: p, Info: Describe(p.Id))).ToList();
        var ids = targets.Select(p => p.Id).ToHashSet();
        foreach (var (process, info) in infos)
        {
            if (info is { } i && !ids.Contains(i.ParentId) && TopLevel(i.ParentId, process))
            {
                Remember(r =>
                {
                    if (r.Apps.Any(a => a.Name.Equals(process.ProcessName, StringComparison.OrdinalIgnoreCase)))
                    {
                        return false;
                    }

                    r.Apps.Add(new App { Name = process.ProcessName, Path = i.Path, Args = i.Args });
                    return true;
                });
            }
        }

        var stopped = 0;
        foreach (var process in targets)
        {
            try
            {
                var name = process.ProcessName;
                process.Kill();
                stopped++;
                if (_logged.Add(name))
                {
                    logger.LogInformation("Program kapatıldı: {Name} ({Reason})", name, reason);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                logger.LogDebug("{Name} kapatılamadı: {Message}", process.ProcessName, ex.Message);
            }
            finally
            {
                process.Dispose();
            }
        }

        return stopped;
    }

    private void Remember(Func<Record, bool> change)
    {
        lock (_gate)
        {
            if (change(_record))
            {
                state.Set(StateKey, _record);
            }
        }
    }

    /// <summary>Ebeveyni explorer/svchost ya da artık yoksa: kendi başına açılmış program (geri açılmalı).</summary>
    private static bool TopLevel(int parentId, Process child)
    {
        try
        {
            using var parent = Process.GetProcessById(parentId);
            // Kimlik yeniden kullanılmış olabilir: çocuktan sonra başlayan "ebeveyn" gerçek ebeveyn değildir.
            if (parent.StartTime > child.StartTime)
            {
                return true;
            }

            return TopLevelParents.Contains(parent.ProcessName);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return true;
        }
    }

    private static (string Path, string Args, int ParentId)? Describe(int processId)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                $"SELECT ExecutablePath, CommandLine, ParentProcessId FROM Win32_Process WHERE ProcessId = {processId}");
            foreach (ManagementObject row in searcher.Get())
            {
                using (row)
                {
                    var path = row["ExecutablePath"] as string;
                    if (string.IsNullOrEmpty(path))
                    {
                        return null;
                    }

                    return (path, ArgumentsOf(row["CommandLine"] as string ?? ""), Convert.ToInt32(row["ParentProcessId"]));
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    /// <summary>Komut satırından exe kısmını atar: "C:\a b\x.exe" --minimized → --minimized.</summary>
    internal static string ArgumentsOf(string commandLine)
    {
        var line = commandLine.TrimStart();
        if (line.StartsWith('"'))
        {
            var close = line.IndexOf('"', 1);
            return close < 0 ? "" : line[(close + 1)..].Trim();
        }

        var space = line.IndexOf(' ');
        return space < 0 ? "" : line[(space + 1)..].Trim();
    }
}
