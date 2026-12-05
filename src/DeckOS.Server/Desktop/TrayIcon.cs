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

            var menu = new ContextMenuStrip { ShowImageMargin = false };
            var title = new ToolStripMenuItem($"DeckOS {info.Version}") { Enabled = false };
            var status = new ToolStripMenuItem("") { Enabled = false };
            var settings = new ToolStripMenuItem("Ayarlar", null, (_, _) => Open(lan.LocalUrl("/admin/")));
            settings.Font = new Font(settings.Font, FontStyle.Bold);
            var connect = new ToolStripMenuItem("Tablet / telefon bağla", null, (_, _) => Open(lan.LocalUrl("/admin/#connect")));
            var copy = new ToolStripMenuItem("", null, (_, _) => CopyAddress());
            var panel = new ToolStripMenuItem("Paneli bu bilgisayarda aç", null, (_, _) => Open(lan.LocalUrl("/")));
            var logs = new ToolStripMenuItem("Günlük klasörü", null, (_, _) => Open(paths.LogDir));
            var exit = new ToolStripMenuItem("Kapat", null, (_, _) => Exit());
            var update = new ToolStripMenuItem("", null, (_, _) => Update()) { Visible = false };
            menu.Items.AddRange([title, status, update, new ToolStripSeparator(), settings, connect, copy, panel, logs, new ToolStripSeparator(), exit]);
            menu.Opening += (_, _) =>
            {
                var clients = connections.Count;
                status.Text = clients == 0 ? "Bağlı cihaz yok" : $"Bağlı cihaz: {clients}";
                var url = lan.NameUrl() ?? lan.PanelUrls().FirstOrDefault();
                copy.Text = url is null ? "Ağ bağlantısı yok" : $"Adresi kopyala  ({url.TrimEnd('/')})";
                copy.Enabled = url is not null;
                var (services, apps) = takeover.Counts;
                var u = updates.Status;
                update.Visible = u.Available;
                update.Text = u.CanInstall ? $"Güncelle → {u.Latest}" : $"Yeni sürüm var: {u.Latest}";
                exit.Text = services + apps == 0 ? "Kapat" : $"Kapat  (durdurulan {services + apps} program geri açılır)";
            };

            _icon = new NotifyIcon
            {
                Icon = LoadIcon(),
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
