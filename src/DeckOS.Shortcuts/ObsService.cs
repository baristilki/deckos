using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using DeckOS.Core.Commands;
using DeckOS.Core.Messaging;
using DeckOS.Core.Settings;

namespace DeckOS.Shortcuts;

/// <summary>settings.json → "obs".</summary>
public sealed class ObsOptions
{
    public bool Enabled { get; set; } = true;

    public string Host { get; set; } = "127.0.0.1";

    /// <summary>0 = OBS'in kendi ayarındaki port (yoksa 4455).</summary>
    public int Port { get; set; }

    /// <summary>Boş = OBS'in kendi WebSocket ayarındaki şifre (bu bilgisayarda kuruluysa okunur).</summary>
    public string Password { get; set; } = "";
}

/// <summary>"obs" topic'i.</summary>
public sealed record ObsSnapshot(
    bool Running,
    bool Connected,
    string? Error,
    bool Streaming,
    bool Recording,
    bool RecordPaused,
    bool VirtualCam,
    string? Scene,
    string[] Scenes,
    ObsInput[] Inputs);

/// <param name="Kind">"desktop" | "mic".</param>
public sealed record ObsInput(string Name, string Kind, bool Muted);

/// <summary>
/// OBS Studio denetimi: OBS'in kendi WebSocket sunucusu (OBS 28+ içinde gelir, sürüm 5 protokolü).
/// Yalnız OBS açıkken ve bir cihaz OBS widget'ını gösterirken bağlanır; kopunca 3 sn'de bir yeniden dener.
/// Şifre ayarda yoksa OBS'in kendi ayar dosyasından (%APPDATA%\obs-studio\plugin_config\obs-websocket\config.json) alınır.
/// </summary>
public sealed class ObsService(IEventBus bus, ISettingsStore settings, ITopicWatchers watchers, ILogger<ObsService> logger) : BackgroundService
{
    public const string Topic = "obs";

    // EventSubscription: Scenes (4) | Inputs (8) | Outputs (64)
    private const int Events = 4 | 8 | 64;

    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonObject?>> _pending = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private ClientWebSocket? _socket;
    private int _requestId;
    private string? _lastKey;

    private bool _connected;
    private string? _error;
    private bool _streaming;
    private bool _recording;
    private bool _recordPaused;
    private bool _virtualCam;
    private string? _scene;
    private string[] _scenes = [];
    private ObsInput[] _inputs = []; // her değişimde yeni dizi: okuyan iş parçacıkları yarım liste görmesin

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var options = settings.Get<ObsOptions>("obs");
            var running = IsObsRunning();
            if (options.Enabled && running && watchers.HasSubscriber(Topic))
            {
                try
                {
                    await RunSessionAsync(options, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex) when (ex is WebSocketException or IOException or InvalidOperationException or JsonException or TimeoutException)
                {
                    _error = ex is WebSocketException
                        ? "OBS'e bağlanılamadı. OBS → Araçlar → WebSocket Sunucu Ayarları'ndan sunucuyu etkinleştir."
                        : ex.Message;
                    logger.LogDebug(ex, "OBS bağlantısı");
                }
                finally
                {
                    _connected = false;
                    _socket?.Dispose();
                    _socket = null;
                    foreach (var tcs in _pending.Values)
                    {
                        tcs.TrySetResult(null);
                    }

                    _pending.Clear();
                }
            }
            else if (!running)
            {
                _error = null;
            }

            Publish(running);
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    // ------------------------------------------------------------------ komutlar

    /// <summary>OBS isteği gönderir. Bağlı değilse ya da OBS hata dönerse InvalidOperationException.</summary>
    public async Task RequestAsync(string type, JsonObject? data = null)
    {
        var response = await SendRequestAsync(type, data);
        if (response is null)
        {
            throw new InvalidOperationException("OBS bağlı değil.");
        }

        var status = response["requestStatus"] as JsonObject;
        if (status?["result"]?.GetValue<bool>() != true)
        {
            throw new InvalidOperationException(status?["comment"]?.GetValue<string>() ?? "OBS isteği reddetti.");
        }
    }

    public bool Connected => _connected;

    /// <summary>İlk mikrofon ya da masaüstü sesi kaynağının OBS'teki adı.</summary>
    public string? FirstInput(string kind) => _inputs.FirstOrDefault(x => x.Kind == kind)?.Name;

    // ------------------------------------------------------------------ bağlantı

    private async Task RunSessionAsync(ObsOptions options, CancellationToken token)
    {
        var (port, password) = ResolveConnection(options);
        var socket = new ClientWebSocket();
        _socket = socket;
        using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            connectTimeout.CancelAfter(TimeSpan.FromSeconds(4));
            await socket.ConnectAsync(new Uri($"ws://{options.Host}:{port}"), connectTimeout.Token);
        }

        // Hello (op 0) → Identify (op 1) → Identified (op 2)
        var hello = await ReceiveAsync(socket, token) ?? throw new IOException("OBS yanıt vermedi.");
        var identify = new JsonObject { ["rpcVersion"] = 1, ["eventSubscriptions"] = Events };
        if (hello["d"]?["authentication"] is JsonObject auth)
        {
            if (string.IsNullOrEmpty(password))
            {
                throw new InvalidOperationException("OBS WebSocket şifre istiyor: Ayarlar → OBS'e şifreyi yaz.");
            }

            identify["authentication"] = Authenticate(password, auth["salt"]!.GetValue<string>(), auth["challenge"]!.GetValue<string>());
        }

        await SendAsync(new JsonObject { ["op"] = 1, ["d"] = identify }, token);
        var identified = await ReceiveAsync(socket, token);
        if (identified?["op"]?.GetValue<int>() != 2)
        {
            throw new InvalidOperationException("OBS şifresi yanlış.");
        }

        _connected = true;
        _error = null;
        logger.LogInformation("OBS'e bağlanıldı");

        var receive = ReceiveLoopAsync(socket, token);
        await RefreshAsync();
        Publish(true);

        // Kimse izlemiyorsa ya da OBS kapandıysa bağlantıyı bırak.
        while (socket.State == WebSocketState.Open && !receive.IsCompleted)
        {
            await Task.WhenAny(receive, Task.Delay(TimeSpan.FromSeconds(3), token));
            if (!watchers.HasSubscriber(Topic) || !settings.Get<ObsOptions>("obs").Enabled)
            {
                try
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
                }
                catch (WebSocketException)
                {
                }

                break;
            }
        }

        await Task.WhenAny(receive, Task.Delay(500, token));
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken token)
    {
        while (socket.State == WebSocketState.Open)
        {
            var message = await ReceiveAsync(socket, token);
            if (message is null)
            {
                return;
            }

            var op = message["op"]?.GetValue<int>();
            var d = message["d"] as JsonObject;
            if (op == 7 && d?["requestId"]?.GetValue<string>() is { } id && _pending.TryRemove(id, out var tcs))
            {
                tcs.TrySetResult(d);
            }
            else if (op == 5 && d is not null)
            {
                OnEvent(d);
            }
        }
    }

    private void OnEvent(JsonObject d)
    {
        var type = d["eventType"]?.GetValue<string>();
        var data = d["eventData"] as JsonObject;
        switch (type)
        {
            case "CurrentProgramSceneChanged":
                _scene = data?["sceneName"]?.GetValue<string>();
                break;
            case "SceneListChanged":
                _scenes = SceneNames(data?["scenes"] as JsonArray);
                break;
            case "StreamStateChanged":
                _streaming = data?["outputActive"]?.GetValue<bool>() == true;
                break;
            case "RecordStateChanged":
                _recording = data?["outputActive"]?.GetValue<bool>() == true;
                _recordPaused = data?["outputState"]?.GetValue<string>() == "OBS_WEBSOCKET_OUTPUT_PAUSED";
                break;
            case "VirtualcamStateChanged":
                _virtualCam = data?["outputActive"]?.GetValue<bool>() == true;
                break;
            case "InputMuteStateChanged":
                var name = data?["inputName"]?.GetValue<string>();
                var muted = data?["inputMuted"]?.GetValue<bool>() == true;
                _inputs = _inputs.Select(x => x.Name == name ? x with { Muted = muted } : x).ToArray();

                break;
            case "InputNameChanged" or "InputCreated" or "InputRemoved":
                _ = RefreshInputsAsync().ContinueWith(_ => Publish(true), TaskScheduler.Default);
                return;
            default:
                return;
        }

        Publish(true);
    }

    private async Task RefreshAsync()
    {
        var scenes = await SendRequestAsync("GetSceneList");
        _scene = scenes?["responseData"]?["currentProgramSceneName"]?.GetValue<string>();
        _scenes = SceneNames(scenes?["responseData"]?["scenes"] as JsonArray);
        _streaming = (await SendRequestAsync("GetStreamStatus"))?["responseData"]?["outputActive"]?.GetValue<bool>() == true;
        var record = (await SendRequestAsync("GetRecordStatus"))?["responseData"];
        _recording = record?["outputActive"]?.GetValue<bool>() == true;
        _recordPaused = record?["outputPaused"]?.GetValue<bool>() == true;
        _virtualCam = (await SendRequestAsync("GetVirtualCamStatus"))?["responseData"]?["outputActive"]?.GetValue<bool>() == true;
        await RefreshInputsAsync();
    }

    /// <summary>OBS'in ses kaynakları: Masaüstü sesi (desktop1-2) ve Mikrofon (mic1-4).</summary>
    private async Task RefreshInputsAsync()
    {
        var special = (await SendRequestAsync("GetSpecialInputs"))?["responseData"] as JsonObject;
        var list = new List<ObsInput>();
        foreach (var (slot, kind) in new[] { ("mic1", "mic"), ("mic2", "mic"), ("mic3", "mic"), ("mic4", "mic"), ("desktop1", "desktop"), ("desktop2", "desktop") })
        {
            if (special?[slot]?.GetValue<string>() is not { Length: > 0 } name)
            {
                continue;
            }

            var mute = await SendRequestAsync("GetInputMute", new JsonObject { ["inputName"] = name });
            list.Add(new ObsInput(name, kind, mute?["responseData"]?["inputMuted"]?.GetValue<bool>() == true));
        }

        _inputs = list.ToArray();
    }

    private static string[] SceneNames(JsonArray? scenes) =>
        scenes is null
            ? []
            : scenes.OfType<JsonObject>()
                .OrderByDescending(s => s["sceneIndex"]?.GetValue<int>() ?? 0) // OBS listesindeki sıra (üstten alta)
                .Select(s => s["sceneName"]?.GetValue<string>())
                .Where(n => !string.IsNullOrEmpty(n))
                .Select(n => n!)
                .ToArray();

    private async Task<JsonObject?> SendRequestAsync(string type, JsonObject? data = null)
    {
        var socket = _socket;
        if (socket is null || socket.State != WebSocketState.Open || !_connected)
        {
            return null;
        }

        var id = Interlocked.Increment(ref _requestId).ToString();
        var tcs = new TaskCompletionSource<JsonObject?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        var d = new JsonObject { ["requestType"] = type, ["requestId"] = id };
        if (data is not null)
        {
            d["requestData"] = data;
        }

        await SendAsync(new JsonObject { ["op"] = 6, ["d"] = d }, CancellationToken.None);
        var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        _pending.TryRemove(id, out _);
        return done == tcs.Task ? tcs.Task.Result : null;
    }

    private async Task SendAsync(JsonObject message, CancellationToken token)
    {
        var socket = _socket ?? throw new IOException("OBS bağlı değil.");
        var bytes = Encoding.UTF8.GetBytes(message.ToJsonString());
        await _sendLock.WaitAsync(token);
        try
        {
            await socket.SendAsync(bytes, WebSocketMessageType.Text, true, token);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private static async Task<JsonObject?> ReceiveAsync(ClientWebSocket socket, CancellationToken token)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, token);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            message.Write(buffer, 0, result.Count);
            if (message.Length > 4 * 1024 * 1024)
            {
                throw new IOException("OBS mesajı çok büyük.");
            }

            if (result.EndOfMessage)
            {
                return JsonNode.Parse(message.ToArray()) as JsonObject;
            }
        }
    }

    private static string Authenticate(string password, string salt, string challenge)
    {
        var secret = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(password + salt)));
        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret + challenge)));
    }

    /// <summary>Port ve şifre: ayarda yoksa OBS'in kendi WebSocket ayar dosyasından.</summary>
    private (int Port, string Password) ResolveConnection(ObsOptions options)
    {
        var port = options.Port;
        var password = options.Password;
        if (port > 0 && !string.IsNullOrEmpty(password))
        {
            return (port, password);
        }

        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "obs-studio", "plugin_config", "obs-websocket", "config.json");
            if (File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject config)
            {
                if (port <= 0 && config["server_port"]?.GetValue<int>() is { } p && p > 0)
                {
                    port = p;
                }

                if (string.IsNullOrEmpty(password) && config["auth_required"]?.GetValue<bool>() != false)
                {
                    password = config["server_password"]?.GetValue<string>() ?? "";
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            logger.LogDebug(ex, "OBS WebSocket ayarı okunamadı");
        }

        return (port > 0 ? port : 4455, password);
    }

    private static bool IsObsRunning()
    {
        var processes = Process.GetProcessesByName("obs64");
        foreach (var p in processes)
        {
            p.Dispose();
        }

        return processes.Length > 0;
    }

    private void Publish(bool running)
    {
        var snapshot = new ObsSnapshot(running, _connected, running ? _error : null, _connected && _streaming, _connected && _recording,
            _connected && _recordPaused, _connected && _virtualCam, _connected ? _scene : null,
            _connected ? _scenes : [], _connected ? _inputs : []);
        var key = JsonSerializer.Serialize(snapshot);
        if (key == _lastKey)
        {
            return;
        }

        _lastKey = key;
        bus.PublishState(Topic, snapshot);
    }
}

/// <summary>
/// obs.scene {name} | obs.toggleStream | obs.toggleRecord | obs.toggleRecordPause | obs.toggleVirtualCam
/// obs.saveReplay | obs.toggleMute {input} (OBS'teki ses kaynağının adı) | obs.toggleMic | obs.toggleDesktop
/// </summary>
public sealed class ObsCommandHandler(ObsService obs) : ICommandHandler
{
    public string Prefix => "obs.";

    public async ValueTask<CommandResult> HandleAsync(CommandRequest request, CancellationToken cancellationToken)
    {
        if (!obs.Connected)
        {
            return CommandResult.Fail("not_connected", "OBS açık değil ya da bağlanılamadı.");
        }

        var args = request.Args;
        string? Arg(string name) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String
            ? e.GetString()
            : null;

        try
        {
            switch (request.Action)
            {
                case "obs.scene" when Arg("name") is { Length: > 0 } scene:
                    await obs.RequestAsync("SetCurrentProgramScene", new JsonObject { ["sceneName"] = scene });
                    break;
                case "obs.toggleStream":
                    await obs.RequestAsync("ToggleStream");
                    break;
                case "obs.toggleRecord":
                    await obs.RequestAsync("ToggleRecord");
                    break;
                case "obs.toggleRecordPause":
                    await obs.RequestAsync("ToggleRecordPause");
                    break;
                case "obs.toggleVirtualCam":
                    await obs.RequestAsync("ToggleVirtualCam");
                    break;
                case "obs.saveReplay":
                    await obs.RequestAsync("SaveReplayBuffer");
                    break;
                case "obs.toggleMute" when Arg("input") is { Length: > 0 } input:
                    await obs.RequestAsync("ToggleInputMute", new JsonObject { ["inputName"] = input });
                    break;
                case "obs.toggleMic" or "obs.toggleDesktop":
                    var kind = request.Action == "obs.toggleMic" ? "mic" : "desktop";
                    if (obs.FirstInput(kind) is not { } source)
                    {
                        return CommandResult.Fail("no_input", kind == "mic" ? "OBS'te mikrofon kaynağı yok." : "OBS'te masaüstü sesi kaynağı yok.");
                    }

                    await obs.RequestAsync("ToggleInputMute", new JsonObject { ["inputName"] = source });
                    break;
                case "obs.scene" or "obs.toggleMute":
                    return CommandResult.Fail("bad_args", "Eksik parametre.");
                default:
                    return CommandResult.Fail("unknown_action", $"Bilinmeyen komut: {request.Action}");
            }
        }
        catch (InvalidOperationException ex)
        {
            return CommandResult.Fail("obs_error", ex.Message);
        }

        return CommandResult.Success();
    }
}
