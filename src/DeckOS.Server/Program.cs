using Microsoft.Extensions.FileProviders;
using DeckOS.Core.Commands;
using DeckOS.Core.Hardware;
using DeckOS.Core.Messaging;
using DeckOS.Core.Settings;
using DeckOS.AiQuota;
using DeckOS.Audio;
using DeckOS.Hardware;
using DeckOS.Lighting;
using DeckOS.Media;
using DeckOS.Shortcuts;
using DeckOS.Server.Config;
using DeckOS.Server.Diagnostics;
using DeckOS.Weather;
using DeckOS.Server;
using DeckOS.Server.Admin;
using DeckOS.Server.Desktop;
using DeckOS.Server.Hub;
using DeckOS.Server.Layout;
using DeckOS.Server.Logging;
using DeckOS.Server.Security;

// Tek kopya: ikinci kez açılırsa (ör. kısayola tekrar tıklandı) yalnız ayar ekranını aç.
using var single = new Mutex(true, @"Global\DeckOS.Server", out var firstInstance);
if (!firstInstance)
{
    try
    {
        new DeckOS.Shortcuts.ShellLauncher(Microsoft.Extensions.Logging.Abstractions.NullLogger<DeckOS.Shortcuts.ShellLauncher>.Instance)
            .Open("http://localhost:8770/admin/");
    }
    catch (Exception)
    {
        // tarayıcı açılamadı: yapacak bir şey yok
    }

    return;
}

// İçerik kökü exe'nin yanı: appsettings.json, sunucu hangi klasörden başlatılırsa başlatılsın bulunur.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});

var serverSection = builder.Configuration.GetSection("Server");
var serverOptions = serverSection.Get<ServerOptions>() ?? new ServerOptions();
// 80 de boşsa dinlenir: tablette port yazmadan http://deckos.local açılsın.
var http80 = serverOptions.Port80 && !serverOptions.Urls.Contains(":80;") && !serverOptions.Urls.EndsWith(":80")
             && ListenPorts.IsFree(80);
builder.WebHost.UseUrls(http80 ? serverOptions.Urls + ";http://0.0.0.0:80" : serverOptions.Urls);
builder.Services.AddSingleton(new ListenPorts(http80));

var paths = AppPaths.Resolve(serverOptions);
builder.Logging.AddProvider(new FileLoggerProvider(Path.Combine(paths.LogDir, "server.log")));

// Beklenmeyen çökme: konsol yokken (kurulu sürüm) iz kalsın.
AppDomain.CurrentDomain.UnhandledException += (_, e) =>
{
    try
    {
        File.AppendAllText(Path.Combine(paths.LogDir, "server.log"),
            $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} crit ÇÖKTÜ: {e.ExceptionObject}{Environment.NewLine}");
    }
    catch (IOException)
    {
    }
};

builder.Services.Configure<ServerOptions>(serverSection);
builder.Services.AddSingleton(paths);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ServerInfo>();
builder.Services.AddSingleton<ConnectionManager>();
builder.Services.AddSingleton<DeckOS.Core.Messaging.ITopicWatchers>(sp => sp.GetRequiredService<ConnectionManager>());
builder.Services.AddSingleton<EventBus>();
builder.Services.AddSingleton<IEventBus>(sp => sp.GetRequiredService<EventBus>());
builder.Services.AddSingleton<CommandRouter>();
builder.Services.AddSingleton<WebSocketHub>();
builder.Services.AddSingleton<WebVersion>();
builder.Services.AddSingleton<ICommandHandler, ServerCommandHandler>();
builder.Services.AddSingleton<ICommandHandler, DeckOS.Server.Desktop.PowerCommandHandler>();

// Ayarlar ilk sırada: sonra başlayan modüller settings.json'u okunmuş bulur.
builder.Services.AddSingleton<SettingsService>();
builder.Services.AddSingleton<ISettingsStore>(sp => sp.GetRequiredService<SettingsService>());
builder.Services.AddSingleton<IStateStore, StateStore>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SettingsService>());
builder.Services.AddSingleton<LayoutService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<LayoutService>());
builder.Services.AddHostedService<DeckOS.Server.Layout.AutoPageService>();
builder.Services.AddHostedService<DeckOS.Server.Desktop.FpsMonitor>();
builder.Services.AddSingleton<DeckOS.Server.Desktop.ProgramsService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<DeckOS.Server.Desktop.ProgramsService>());
builder.Services.AddSingleton<ICommandHandler, DeckOS.Server.Desktop.ProgramCommandHandler>();
builder.Services.AddSingleton<SecurityPolicy>();
builder.Services.AddSingleton<DeviceRegistry>();
builder.Services.AddSingleton<PairingService>();
builder.Services.AddSingleton<SystemPower>();
builder.Services.AddSingleton<LanInfo>();

// Ağ: güvenlik duvarı izni ve "deckos.local" adı (kullanıcı hiçbir ayar yapmadan tabletten bağlansın).
builder.Services.AddHostedService<FirewallSetup>();
builder.Services.AddSingleton<MdnsResponder>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MdnsResponder>());

// Üretici servis/programlarını durdurma: modüllerden önce kayıtlı, böylece kapanışta en son durur
// (OpenRGB kapandıktan sonra programlar geri açılır).
builder.Services.AddSingleton<TakeoverService>();
builder.Services.AddSingleton<IAppTakeover>(sp => sp.GetRequiredService<TakeoverService>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<TakeoverService>());

// Modüller. Yeni özellik = yeni satır.
builder.Services.AddHardwareModule(builder.Configuration);
builder.Services.AddWeatherModule();
builder.Services.AddMediaModule();
builder.Services.AddAudioModule();
builder.Services.AddShortcutsModule();
builder.Services.AddAiQuotaModule();
builder.Services.AddLightingModule();

// Çalışan programlar (CPU / RAM / GPU): yalnız widget'ı gösteren bir istemci varken ölçer.
builder.Services.AddSingleton<ProcessMonitor>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ProcessMonitor>());
builder.Services.AddSingleton<ProcessIcons>();
builder.Services.AddSingleton<ICommandHandler, ProcessCommandHandler>();

// GitHub üzerinden güncelleme.
builder.Services.AddSingleton<UpdateService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<UpdateService>());

// Saatin yanındaki simge.
builder.Services.AddHostedService<TrayIcon>();

var app = builder.Build();

app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });

// Ana ekran ikonu teşhisi: iPad'in hangi ikonu istediği ve sonuç (iOS çekemezse ekran görüntüsü koyar).
app.Use(async (context, next) =>
{
    await next();
    var path = context.Request.Path.Value ?? "";
    if (path.Contains("touch-icon", StringComparison.OrdinalIgnoreCase) || path.EndsWith("manifest.json", StringComparison.OrdinalIgnoreCase))
    {
        app.Logger.LogInformation("İkon isteği {Path} → {Status} ({Agent})", path, context.Response.StatusCode,
            context.Request.Headers.UserAgent.ToString() is { Length: > 60 } ua ? ua[..60] : context.Request.Headers.UserAgent.ToString());
    }
});

var webRoot = paths.WebRoot;
if (webRoot is not null)
{
    var files = new PhysicalFileProvider(webRoot);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = files,
        // Tabletler her açılışta ETag ile kontrol etsin: güncelleme sonrası eski JS'le takılı kalmasınlar.
        OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache",
    });
}

app.MapGet("/api/health", (ServerInfo info, ConnectionManager connections) =>
    Results.Json(new
    {
        ok = true,
        version = info.Version,
        elevated = info.Elevated,
        clients = connections.Count,
    }, ProtocolJson.Options));

// iPad (iOS 9) "ekranı açık tut": panel 15 sn'de bir buraya gider. 204 sayfayı değiştirmez ama iOS kilit sayacını sıfırlar.
app.MapGet("/api/awake", () => Results.NoContent());

app.MapGet("/api/topics/{topic}", (string topic, IEventBus bus) =>
    bus.TryGetState(topic, out var data)
        ? Results.Json(data, ProtocolJson.Options)
        : Results.NotFound());

app.MapMediaEndpoints();
app.MapGameEndpoints();
app.MapProcessEndpoints();
DeckOS.Server.Desktop.ProgramEndpoints.MapProgramEndpoints(app);
app.MapClientLog();
app.MapAdmin();

app.Map("/ws", (HttpContext context, WebSocketHub hub) => hub.HandleAsync(context));

app.Lifetime.ApplicationStarted.Register(() =>
{
    var info = app.Services.GetRequiredService<ServerInfo>();
    app.Logger.LogInformation("DeckOS {Version} hazır. Yönetici: {Elevated}. Web: {WebRoot}. Ayarlar: {ConfigDir}",
        info.Version, info.Elevated, webRoot ?? "(yok)", paths.ConfigDir);
    var lan = app.Services.GetRequiredService<LanInfo>();
    if (!http80 && serverOptions.Port80)
    {
        app.Logger.LogInformation("80 portu başka bir programda: ad ile açarken port da yazılmalı (:{Port})", lan.Port);
    }

    foreach (var url in lan.PanelUrls())
    {
        app.Logger.LogInformation("Tablet tarayıcısında aç: {Url}", url);
    }

    if (!info.Elevated)
    {
        app.Logger.LogWarning("Yönetici olarak çalışmıyor: CPU sıcaklığı, voltaj ve fan sensörleri eksik olabilir.");
    }
});

app.Lifetime.ApplicationStopping.Register(() => app.Logger.LogInformation("DeckOS kapanıyor"));

app.Run();
