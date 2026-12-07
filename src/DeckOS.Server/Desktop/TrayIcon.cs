using System.Drawing;
using System.Windows.Forms;
using DeckOS.Core.Hardware;
using DeckOS.Core.Settings;
using DeckOS.Server.Hub;
using DeckOS.Server.Security;
using DeckOS.Shortcuts;
using Microsoft.Win32;

namespace DeckOS.Server.Desktop;

/// <summary>
/// Saatin yanındaki DeckOS simgesi. Çift tık / "Ayarlar": ayar ekranını tarayıcıda açar.
/// "Kapat": sunucuyu kapatır (durdurulan servis ve programlar geri açılır).
/// Mesaj döngüsü ayrıca uyku/uyanma ve Windows kapanışı bildirimlerini alır.
/// </summary>
public sealed class TrayIcon(
    IHostApplicationLifetime lifetime,
    ServerInfo info,
    LanInfo lan,
    AppPaths paths,
    ConnectionManager connections,
    TakeoverService takeover,
    SystemPower power,
    ShellLauncher launcher,
    IStateStore state,
    ISettingsStore settingsStore,
    PairingService pairing,
    UpdateService updates,
    ILogger<TrayIcon> logger) : IHostedService
{
    private const string IntroKey = "trayIntro";

    private Thread? _thread;
    private NotifyIcon? _icon;
    private Control? _invoker;

    public sealed class Intro
    {
        public bool Shown { get; set; }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "DeckOS tepsi" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        // BeginInvoke: Windows kapanırken UI iş parçacığı sunucunun durmasını bekliyor olabilir.
        if (_invoker is { IsHandleCreated: true } invoker)
        {
            try
            {
                invoker.BeginInvoke(() =>
                {
                    if (_icon is not null)
                    {
                        _icon.Visible = false;
                        _icon.Dispose();
                    }

                    Application.ExitThread();
                });
            }
            catch (InvalidOperationException)
            {
            }
        }

        return Task.CompletedTask;
    }

    private void Run()
    {
        try
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            _invoker = new Control();
            _invoker.CreateControl();

            var trayIcon = LoadIcon();
            var menu = TrayMenu.Create();
            var header = new TrayMenu.Header(trayIcon) { Title = $"DeckOS {info.Version}" };
            var update = TrayMenu.Item("", TrayMenu.GlyphDownload, (_, _) => Update(), Color.White);
            update.Tag = "accent";
            update.Visible = false;
            var panel = TrayMenu.Item("Paneli aç", TrayMenu.GlyphHome, (_, _) => Open(lan.LocalUrl("/")));
            panel.ShortcutKeyDisplayString = "bu bilgisayarda";
            var settings = TrayMenu.Item("Ayarlar", TrayMenu.GlyphSettings, (_, _) => Open(lan.LocalUrl("/admin/")));
            settings.Font = new Font(menu.Font, FontStyle.Bold);
            var devices = TrayMenu.Item("Bağlı cihazlar", TrayMenu.GlyphDevices);
            TrayMenu.Round(devices.DropDown);
            devices.DropDown.BackColor = TrayMenu.Back;
            devices.DropDown.Renderer = menu.Renderer;
            devices.DropDown.Padding = menu.Padding;
            devices.DropDown.Font = menu.Font;
            var connect = TrayMenu.Item("Tablet / telefon bağla", TrayMenu.GlyphPhone, (_, _) => Open(lan.LocalUrl("/admin/#connect")));
            var copy = TrayMenu.Item("Adresi kopyala", TrayMenu.GlyphCopy, (_, _) => CopyAddress());
            var updatesItem = TrayMenu.Item("Güncellemeler", TrayMenu.GlyphUpdate, (_, _) => Open(lan.LocalUrl("/admin/#updates")));
            var logs = TrayMenu.Item("Günlük klasörü", TrayMenu.GlyphFolder, (_, _) => Open(paths.LogDir));
            var exit = TrayMenu.Item("Kapat", TrayMenu.GlyphPower, (_, _) => Exit());
            exit.Tag = "danger";
            foreach (var item in new[] { panel, settings, devices, connect, copy, updatesItem, logs, exit })
            {
                item.ShowShortcutKeys = true;
            }

            menu.Items.AddRange([
                header, update, new ToolStripSeparator(),
                panel, settings, devices, connect, copy, updatesItem,
                new ToolStripSeparator(), logs, exit,
            ]);

            // Menü açılırken hiçbir şey hesaplanmaz (ağ kartlarını taramak yavaş): bilgiler arka planda hazır tutulur.
            RefreshSnapshot();
            using var refresher = new System.Threading.Timer(_ => RefreshSnapshot(), null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));
            menu.Opening += (_, _) =>
            {
                var snap = _snapshot;
                var count = snap.Devices.Count;
                header.Status = snap.Url is null ? "Ağ bağlantısı yok" : count == 0 ? "Çalışıyor · bağlı cihaz yok" : $"Çalışıyor · {count} cihaz bağlı";
                header.Online = snap.Url is not null;
                copy.Enabled = snap.Url is not null;
                copy.ShortcutKeyDisplayString = snap.Url is null ? "ağ yok" : Short(snap.Url);
                devices.ShortcutKeyDisplayString = count == 0 ? "yok" : count.ToString();
                devices.DropDownItems.Clear();
                foreach (var device in snap.Devices)
                {
                    var row = TrayMenu.Item(device.Name, device.Pc ? TrayMenu.GlyphPc : TrayMenu.GlyphTablet, (_, _) => Open(lan.LocalUrl("/admin/#devices")));
                    row.ShortcutKeyDisplayString = device.Address;
                    row.ShowShortcutKeys = true;
                    devices.DropDownItems.Add(row);
                }

                if (count == 0)
                {
                    devices.DropDownItems.Add(new ToolStripMenuItem("Şu an bağlı cihaz yok") { Enabled = false });
                }

                devices.DropDownItems.Add(new ToolStripSeparator());
                devices.DropDownItems.Add(TrayMenu.Item("Cihazları yönet", TrayMenu.GlyphSettings, (_, _) => Open(lan.LocalUrl("/admin/#devices"))));
                devices.DropDownItems.Add(TrayMenu.Item("Yeni cihaz bağla", TrayMenu.GlyphPhone, (_, _) => Open(lan.LocalUrl("/admin/#connect"))));

                var status = snap.Update;
                update.Visible = status.Available;
                update.Text = status.CanInstall ? $"Güncelle → {status.Latest}" : $"Yeni sürüm: {status.Latest}";
                updatesItem.ShortcutKeyDisplayString = status.Available ? "yeni sürüm var" : $"{status.Current} · güncel";
                var stopped = snap.Stopped;
                exit.ShortcutKeyDisplayString = stopped == 0 ? "" : $"{stopped} program geri açılır";
                header.Invalidate();
            };

            // Pencere ve yerleşim baştan hazır olsun: ilk sağ tıkta beklemesin.
            _ = menu.Handle;
            menu.PerformLayout();

            _icon = new NotifyIcon
            {
                Icon = trayIcon,
                Text = "DeckOS",
                ContextMenuStrip = menu,
                Visible = true,
            };
            _icon.BalloonTipClicked += (_, _) =>
            {
                var action = _balloonClick;
                _balloonClick = null;
                action?.Invoke();
            };
            _icon.MouseDoubleClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    Open(lan.LocalUrl("/admin/"));
                }
            };
            // Sol tek tık da menüyü açsın (sağ tıkı bilmeyen için).
            _icon.MouseUp += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    typeof(NotifyIcon).GetMethod("ShowContextMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        ?.Invoke(_icon, null);
                }
            };

            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.SessionEnding += (_, _) => power.MarkSessionEnding();
            SystemEvents.SessionEnded += (_, _) =>
            {
                // Windows bu çağrı dönünce süreci bitirir: fanları BIOS'a bırakabilmek için kısa süre bekle.
                power.MarkSessionEnding();
                lifetime.StopApplication();
                lifetime.ApplicationStopped.WaitHandle.WaitOne(TimeSpan.FromSeconds(8));
            };

            // Konsol yokken eşleştirme kodu kaybolmasın: Windows bildirimi.
            // Bildirime tıklamak = izin ver (kod yazmaya gerek kalmaz).
            pairing.CodeIssued += (id, name, remote, code) => _invoker.BeginInvoke(() =>
                Balloon(60000, $"{name} bağlanmak istiyor",
                    $"İzin vermek için bu bildirime tıklayın. Ya da kodu o cihaza yazın: {code[..3]} {code[3..]}  ({remote.Split(':')[0]})",
                    ToolTipIcon.Info, () => pairing.Approve(id)));
            pairing.Paired += name => _invoker.BeginInvoke(() =>
                Balloon(5000, $"{name} bağlandı", "Bu cihaz artık DeckOS'u kontrol edebilir. Cihazlar sayfasından kaldırabilirsiniz.", ToolTipIcon.None));

            updates.Found += u => _invoker.BeginInvoke(() =>
                Balloon(15000, $"DeckOS {u.Latest} çıktı",
                    settingsStore.Get<UpdateOptions>("update").AutoInstall && updates.AutoInstallable
                        ? "Güncelleme kuruluyor; DeckOS birkaç saniye içinde yeniden açılır."
                        : "Güncellemek için saatin yanındaki DeckOS simgesine sağ tıklayın.",
                    ToolTipIcon.Info, () => Open(lan.LocalUrl("/admin/#updates"))));

            ShowIntroOnce();
            Application.Run();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Tepsi simgesi açılamadı");
        }
        finally
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        }
    }

    private sealed record MenuDevice(string Name, string Address, bool Pc);

    private sealed record MenuSnapshot(string? Url, IReadOnlyList<MenuDevice> Devices, UpdateStatus Update, int Stopped);

    private volatile MenuSnapshot _snapshot = null!;

    /// <summary>Menünün gösterdiği bilgiler. Zamanlayıcıdan (arka planda) çağrılır.</summary>
    private void RefreshSnapshot()
    {
        try
        {
            var url = lan.NameUrl() ?? lan.PanelUrls().FirstOrDefault();
            // Aynı cihazın birden çok bağlantısı (ör. iki sekme) tek satır.
            var devices = connections.All
                .Select(c => new MenuDevice(
                    c.DeviceName ?? (c.IsTrusted ? "Bu bilgisayar" : "Eşleşmemiş cihaz"),
                    Address(c.Remote),
                    c.IsTrusted))
                .DistinctBy(d => (d.Name, d.Address))
                .OrderBy(d => d.Pc)
                .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            var (services, apps) = takeover.Counts;
            _snapshot = new MenuSnapshot(url, devices, updates.Status, services + apps);
        }
        catch (Exception ex) when (ex is System.Net.NetworkInformation.NetworkInformationException or InvalidOperationException)
        {
            logger.LogDebug("Menü bilgisi yenilenemedi: {Message}", ex.Message);
        }
    }

    /// <summary>"::ffff:192.168.1.5:51234" → "192.168.1.5"; kendi bilgisayarı → "localhost".</summary>
    private static string Address(string remote)
    {
        var colon = remote.LastIndexOf(':');
        var ip = colon > 0 ? remote[..colon] : remote;
        ip = ip.Replace("::ffff:", "").Trim('[', ']');
        return ip is "127.0.0.1" or "::1" ? "localhost" : ip;
    }

    private static string Short(string url) => url.Replace("http://", "").TrimEnd('/');

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            logger.LogInformation("Bilgisayar uykuya geçiyor");
        }
        else if (e.Mode == PowerModes.Resume)
        {
            logger.LogInformation("Bilgisayar uykudan döndü: ışık ve fan ayarları yeniden uygulanacak");
            power.RaiseResumed();
        }
    }

    private Action? _balloonClick;

    /// <summary>Windows bildirimi. onClick: bildirime tıklanınca (yalnız en son gösterilen için).</summary>
    private void Balloon(int timeout, string title, string text, ToolTipIcon icon, Action? onClick = null)
    {
        if (_icon is null)
        {
            return;
        }

        _balloonClick = onClick;
        _icon.ShowBalloonTip(timeout, title, text, icon);
    }

    private void ShowIntroOnce()
    {
        if (state.Get<Intro>(IntroKey)?.Shown == true || _icon is null)
        {
            return;
        }

        var ip = lan.PanelUrls().FirstOrDefault() ?? lan.LocalUrl();
        var url = lan.NameUrl() is { } name ? $"{name} (ya da {ip})" : ip;
        Balloon(10000, "DeckOS çalışıyor",
            $"Tablette ya da telefonda {url} adresini açın. Ayarlar için saatin yanındaki DeckOS simgesine çift tıklayın.",
            ToolTipIcon.Info);
        state.Set(IntroKey, new Intro { Shown = true });
    }

    private void CopyAddress()
    {
        var url = lan.NameUrl() ?? lan.PanelUrls().FirstOrDefault();
        if (url is null)
        {
            return;
        }

        try
        {
            Clipboard.SetText(url);
            Balloon(4000, "Adres kopyalandı", url, ToolTipIcon.None);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
        }
    }

    private void Open(string target)
    {
        try
        {
            launcher.Open(target);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Açılamadı: {Target}: {Message}", target, ex.Message);
        }
    }

    private async void Update()
    {
        if (!updates.Status.CanInstall)
        {
            Open(lan.LocalUrl("/admin/#updates"));
            return;
        }

        Balloon(8000, $"DeckOS {updates.Status.Latest} kuruluyor",
            updates.AutoInstallable ? "İndiriliyor; kurulumdan sonra kendiliğinden açılır." : "Kaynak güncelleniyor ve derleniyor; bitince kendiliğinden açılır.",
            ToolTipIcon.Info);
        if (await updates.InstallAsync() is { } error)
        {
            Balloon(8000, "Güncellenemedi", error, ToolTipIcon.Warning);
        }
    }

    private void Exit()
    {
        logger.LogInformation("Tepsi simgesinden kapatılıyor");
        lifetime.StopApplication();
    }

    private static Icon LoadIcon()
    {
        using var stream = typeof(TrayIcon).Assembly.GetManifestResourceStream("DeckOS.Server.tray.ico");
        return stream is null ? SystemIcons.Application : new Icon(stream, SystemInformation.SmallIconSize);
    }
}
