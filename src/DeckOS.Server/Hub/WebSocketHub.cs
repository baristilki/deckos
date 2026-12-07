using System.Buffers;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.Extensions.Options;
using DeckOS.Core.Commands;
using DeckOS.Core.Messaging;
using DeckOS.Server.Security;

namespace DeckOS.Server.Hub;

/// <summary>/ws uç noktası: bağlantı yaşam döngüsü ve istemci mesajlarının işlenmesi (docs/protocol.md).</summary>
public sealed class WebSocketHub(
    ConnectionManager connections,
    EventBus bus,
    CommandRouter router,
    ServerInfo info,
    SecurityPolicy security,
    PairingService pairing,
    DeviceRegistry devices,
    IOptions<ServerOptions> options,
    IHostApplicationLifetime lifetime,
    WebVersion webVersion,
    ILogger<WebSocketHub> logger)
{
    private const int MaxTopicsPerMessage = 64;

    public async Task HandleAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsync("WebSocket bağlantısı bekleniyor.");
            return;
        }

        var opt = options.Value;
        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var remoteIp = context.Connection.RemoteIpAddress;
        var remote = $"{remoteIp}:{context.Connection.RemotePort}";
        // Loopback = PC'nin kendisi veya USB'deki Android (adb reverse): fiziksel erişim var, güvenilir.
        var trusted = opt.TrustLoopback
                      && remoteIp is not null
                      && System.Net.IPAddress.IsLoopback(remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4() : remoteIp);
        var client = new ClientConnection(Guid.NewGuid().ToString("N")[..12], remote, trusted, socket, opt.SendQueueCapacity);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(
            context.RequestAborted, lifetime.ApplicationStopping);

        connections.Add(client);
        logger.LogInformation("İstemci bağlandı: {Id} {Remote} (toplam {Count})", client.Id, remote, connections.Count);

        var sendLoop = client.RunSendLoopAsync(cts.Token);
        var auth = new AuthInfo(security.RequirePairing, trusted, security.GuestView);
        client.Enqueue(ProtocolJson.Serialize(new HelloMessage(info.ToIdentity(), bus.StateTopics, auth) { Web = webVersion.Current }));
        if (trusted)
        {
            client.Enqueue(pairing.CurrentNotice());
        }
        var closeStatus = WebSocketCloseStatus.NormalClosure;

        try
        {
            closeStatus = await ReceiveLoopAsync(client, socket, opt.MaxMessageBytes, cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException ex)
        {
            logger.LogDebug(ex, "İstemci bağlantısı koptu: {Id}", client.Id);
        }
        finally
        {
            connections.Remove(client.Id);
            pairing.Forget(client.Id);
            client.CompleteOutbox();
            try
            {
                // Kuyrukta kalanları gönder; istemci yanıt vermiyorsa 2 sn sonra vazgeç.
                await sendLoop.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (TimeoutException)
            {
                await cts.CancelAsync();
            }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
            {
            }

            // Gönderim döngüsü bittikten sonra: WebSocket aynı anda iki gönderime izin vermez.
            await TryCloseAsync(socket, closeStatus);
            logger.LogInformation("İstemci ayrıldı: {Id} (toplam {Count})", client.Id, connections.Count);
        }
    }

    /// <returns>Bağlantı kapatılırken kullanılacak durum kodu.</returns>
    private async Task<WebSocketCloseStatus> ReceiveLoopAsync(ClientConnection client, WebSocket socket, int maxBytes, CancellationToken ct)
    {
        var chunk = ArrayPool<byte>.Shared.Rent(4096);
        var message = new ArrayBufferWriter<byte>(4096);
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                message.ResetWrittenCount();
                ValueWebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(chunk.AsMemory(), ct);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return WebSocketCloseStatus.NormalClosure;
                    }

                    if (message.WrittenCount + result.Count > maxBytes)
                    {
                        logger.LogWarning("İstemci {Id} {Max} byte sınırını aştı; bağlantı kapatılıyor", client.Id, maxBytes);
                        return WebSocketCloseStatus.MessageTooBig;
                    }

                    message.Write(chunk.AsSpan(0, result.Count));
                }
                while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Text)
                {
                    HandleMessage(client, message.WrittenSpan, ct);
                }
            }

            return WebSocketCloseStatus.NormalClosure;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
    }

    private void HandleMessage(ClientConnection client, ReadOnlySpan<byte> utf8, CancellationToken ct)
    {
        JsonDocument document;
        try
        {
            var reader = new Utf8JsonReader(utf8);
            document = JsonDocument.ParseValue(ref reader);
        }
        catch (JsonException)
        {
            SendError(client, "bad_json", "Geçersiz JSON.");
            return;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("type", out var typeElement)
                || typeElement.ValueKind != JsonValueKind.String)
            {
                SendError(client, "bad_message", "Mesaj 'type' alanı olan bir JSON nesnesi olmalı.");
                return;
            }

            switch (typeElement.GetString())
            {
                case "ping":
                    var ts = root.TryGetProperty("ts", out var tsElement) && tsElement.TryGetInt64(out var clientTs)
                        ? clientTs
                        : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    client.Enqueue(ProtocolJson.Serialize(new PongMessage(ts)));
                    break;

                case "auth":
                    var token = root.TryGetProperty("token", out var tokenElement) && tokenElement.ValueKind == JsonValueKind.String
                        ? tokenElement.GetString()
                        : null;
                    var device = token is null ? null : devices.Authenticate(token, client.Remote);
                    if (device is not null)
                    {
                        client.Authenticate(device);
                        logger.LogInformation("Cihaz doğrulandı: {Device} ({Remote})", device, client.Remote);
                    }

                    client.Enqueue(ProtocolJson.Serialize(new AuthResultMessage(device is not null, device)));
                    break;

                case "pair.request":
                    var name = root.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
                        ? nameElement.GetString()
                        : null;
                    client.Enqueue(ProtocolJson.Serialize(pairing.Request(client, name)));
                    break;

                case "pair.approve":
                    // Yalnız PC'nin kendisindeki panel: bekleyen isteği kod yazmadan onayla.
                    if (client.IsTrusted && root.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String)
                    {
                        pairing.Approve(idElement.GetString()!);
                    }

                    break;

                case "pair.confirm":
                    var code = root.TryGetProperty("code", out var codeElement) ? codeElement.ToString() : null;
                    client.Enqueue(ProtocolJson.Serialize(pairing.Confirm(client, code)));
                    break;

                case "sub":
                    if (!security.CanView(client))
                    {
                        SendError(client, "unauthorized", "Önce bu cihazı eşleştirin.");
                        break;
                    }

                    if (ReadTopics(client, root) is { } subTopics)
                    {
                        var added = client.Subscribe(subTopics);
                        foreach (var payload in bus.SerializeRetained(added))
                        {
                            client.Enqueue(payload);
                        }
                    }

                    break;

                case "unsub":
                    if (ReadTopics(client, root) is { } unsubTopics)
                    {
                        client.Unsubscribe(unsubTopics);
                    }

                    break;

                case "cmd":
                    HandleCommand(client, root, ct);
                    break;

                default:
                    SendError(client, "unknown_type", $"Bilinmeyen mesaj tipi: {typeElement.GetString()}");
                    break;
            }
        }
    }

    private List<string>? ReadTopics(ClientConnection client, JsonElement root)
    {
        if (!root.TryGetProperty("topics", out var topics) || topics.ValueKind != JsonValueKind.Array)
        {
            SendError(client, "bad_message", "'topics' bir dizi olmalı.");
            return null;
        }

        var list = new List<string>();
        foreach (var item in topics.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } topic)
            {
                list.Add(topic);
            }

            if (list.Count >= MaxTopicsPerMessage)
            {
                break;
            }
        }

        return list;
    }

    private void HandleCommand(ClientConnection client, JsonElement root, CancellationToken ct)
    {
        string? id = null;
        if (root.TryGetProperty("id", out var idElement))
        {
            id = idElement.ValueKind switch
            {
                JsonValueKind.String => idElement.GetString(),
                JsonValueKind.Number => idElement.GetRawText(),
                _ => null,
            };
        }

        if (!root.TryGetProperty("action", out var actionElement)
            || actionElement.ValueKind != JsonValueKind.String
            || string.IsNullOrEmpty(actionElement.GetString()))
        {
            client.Enqueue(ProtocolJson.Serialize(new ResultMessage(
                id, false, null, new ErrorInfo("bad_message", "'action' alanı gerekli."))));
            return;
        }

        if (!security.CanCommand(client))
        {
            client.Enqueue(ProtocolJson.Serialize(new ResultMessage(
                id, false, null, new ErrorInfo("unauthorized", "Bu cihaz eşleştirilmemiş."))));
            return;
        }

        // Clone: JsonDocument bu metottan sonra dispose edilir, komut ise async çalışır.
        var args = root.TryGetProperty("args", out var argsElement) ? argsElement.Clone() : default;
        var request = new CommandRequest(id, actionElement.GetString()!, args, client.Id);

        // Uzun süren bir komut aynı istemcinin diğer mesajlarını (ping, sub) bekletmesin.
        _ = Task.Run(async () =>
        {
            var result = await router.ExecuteAsync(request, ct);
            client.Enqueue(ProtocolJson.Serialize(new ResultMessage(id, result.Ok, result.Data, result.Error)));
        }, CancellationToken.None);
    }

    private static void SendError(ClientConnection client, string code, string message) =>
        client.Enqueue(ProtocolJson.Serialize(new ErrorMessage(code, message)));

    private static async Task TryCloseAsync(WebSocket socket, WebSocketCloseStatus status)
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
        {
            return;
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await socket.CloseOutputAsync(status, null, timeout.Token);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
        }
    }
}
