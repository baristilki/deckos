using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.FileProviders;
using PcCompanion.Core.Commands;
using PcCompanion.Core.Messaging;
using PcCompanion.Core.Settings;
using PcCompanion.AiQuota;
using PcCompanion.Audio;
using PcCompanion.Hardware;
using PcCompanion.Lighting;
using PcCompanion.Media;
using PcCompanion.Shortcuts;
using PcCompanion.Server.Config;
using PcCompanion.Server.Diagnostics;
using PcCompanion.Weather;
using PcCompanion.Server;
using PcCompanion.Server.Admin;
using PcCompanion.Server.Hub;
using PcCompanion.Server.Layout;
using PcCompanion.Server.Logging;
using PcCompanion.Server.Security;

// İçerik kökü exe'nin yanı: appsettings.json, sunucu hangi klasörden başlatılırsa başlatılsın bulunur.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});

var serverSection = builder.Configuration.GetSection("Server");
var serverOptions = serverSection.Get<ServerOptions>() ?? new ServerOptions();
builder.WebHost.UseUrls(serverOptions.Urls);

var paths = AppPaths.Resolve(serverOptions);
builder.Logging.AddProvider(new FileLoggerProvider(Path.Combine(paths.LogDir, "server.log")));

builder.Services.Configure<ServerOptions>(serverSection);
builder.Services.AddSingleton(paths);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ServerInfo>();
builder.Services.AddSingleton<ConnectionManager>();
builder.Services.AddSingleton<EventBus>();
builder.Services.AddSingleton<IEventBus>(sp => sp.GetRequiredService<EventBus>());
builder.Services.AddSingleton<CommandRouter>();
builder.Services.AddSingleton<WebSocketHub>();
builder.Services.AddSingleton<ICommandHandler, ServerCommandHandler>();

// Ayarlar ilk sırada: sonra başlayan modüller settings.json'u okunmuş bulur.
builder.Services.AddSingleton<SettingsService>();
builder.Services.AddSingleton<ISettingsStore>(sp => sp.GetRequiredService<SettingsService>());
builder.Services.AddSingleton<IStateStore, StateStore>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SettingsService>());
builder.Services.AddSingleton<LayoutService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<LayoutService>());
builder.Services.AddSingleton<SecurityPolicy>();
builder.Services.AddSingleton<DeviceRegistry>();
builder.Services.AddSingleton<PairingService>();

// Modüller. Yeni özellik = yeni satır.
builder.Services.AddHardwareModule(builder.Configuration);
builder.Services.AddWeatherModule();
builder.Services.AddMediaModule();
builder.Services.AddAudioModule();
builder.Services.AddShortcutsModule();
builder.Services.AddAiQuotaModule();
builder.Services.AddLightingModule();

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

app.MapGet("/api/topics/{topic}", (string topic, IEventBus bus) =>
    bus.TryGetState(topic, out var data)
        ? Results.Json(data, ProtocolJson.Options)
        : Results.NotFound());

app.MapMediaEndpoints();
app.MapClientLog();
app.MapAdmin();

app.Map("/ws", (HttpContext context, WebSocketHub hub) => hub.HandleAsync(context));

app.Lifetime.ApplicationStarted.Register(() =>
{
    var info = app.Services.GetRequiredService<ServerInfo>();
    var port = System.Text.RegularExpressions.Regex.Match(serverOptions.Urls, @":(\d+)").Groups[1].Value;
    app.Logger.LogInformation("PcCompanion {Version} hazır. Yönetici: {Elevated}. Web: {WebRoot}. Ayarlar: {ConfigDir}",
        info.Version, info.Elevated, webRoot ?? "(yok)", paths.ConfigDir);
    foreach (var ip in LanAddresses())
    {
        app.Logger.LogInformation("Tablet tarayıcısında aç: http://{Ip}:{Port}/", ip, port);
    }

    if (!info.Elevated)
    {
        app.Logger.LogWarning("Yönetici olarak çalışmıyor: CPU sıcaklığı, voltaj ve fan sensörleri eksik olabilir.");
    }
});

app.Run();

static IEnumerable<string> LanAddresses() =>
    NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up
                    && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
        .Select(a => a.Address.ToString())
        .Distinct();
