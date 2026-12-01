using System.Collections.Concurrent;

namespace PcCompanion.Server.Hub;

public sealed class ConnectionManager
{
    private readonly ConcurrentDictionary<string, ClientConnection> _clients = new();

    public int Count => _clients.Count;

    public void Add(ClientConnection client) => _clients[client.Id] = client;

    public void Remove(string id) => _clients.TryRemove(id, out _);

    /// <summary>Yalnızca PC'nin kendisindeki bağlantılara (ör. eşleştirme kodu).</summary>
    public void SendToTrusted(byte[] payload)
    {
        foreach (var client in _clients.Values)
        {
            if (client.IsTrusted)
            {
                client.Enqueue(payload);
            }
        }
    }

    /// <summary>
    /// Topic'e abone istemcilere gönderir. Mesaj yalnızca en az bir abone varsa ve bir kez serialize edilir.
    /// </summary>
    public void Broadcast(string topic, Func<byte[]> serialize)
    {
        byte[]? payload = null;
        foreach (var client in _clients.Values)
        {
            if (!client.IsSubscribed(topic))
            {
                continue;
            }

            payload ??= serialize();
            client.Enqueue(payload);
        }
    }
}
