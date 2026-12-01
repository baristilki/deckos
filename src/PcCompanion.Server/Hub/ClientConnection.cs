using System.Net.WebSockets;
using System.Threading.Channels;
using PcCompanion.Core.Messaging;

namespace PcCompanion.Server.Hub;

/// <summary>
/// Tek bir WebSocket istemcisi. Gönderimler kendi kuyruğundan tek bir döngüyle yapılır;
/// böylece yavaş bir istemci yayın yapan servisi veya diğer istemcileri bekletmez.
/// </summary>
public sealed class ClientConnection
{
    private readonly WebSocket _socket;
    private readonly Channel<byte[]> _outbox;
    private readonly Lock _subscriptionLock = new();
    private readonly List<string> _subscriptions = [];

    public ClientConnection(string id, string remote, bool trusted, WebSocket socket, int queueCapacity)
    {
        Id = id;
        Remote = remote;
        IsTrusted = trusted;
        _socket = socket;
        _outbox = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(Math.Max(4, queueCapacity))
        {
            // State mesajları tam anlık görüntü: eskisini düşürmek veri kaybı değildir.
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
    }

    public string Id { get; }

    public string Remote { get; }

    public DateTimeOffset ConnectedAt { get; } = DateTimeOffset.UtcNow;

    /// <summary>PC'nin kendisinden (localhost, USB adb reverse): eşleştirmesiz tam yetki.</summary>
    public bool IsTrusted { get; }

    /// <summary>Token ile doğrulanmış cihazın adı; doğrulanmamışsa null.</summary>
    public string? DeviceName { get; private set; }

    public bool IsAuthenticated => DeviceName is not null;

    public void Authenticate(string deviceName) => DeviceName = deviceName;

    /// <summary>Kuyruğa ekler; bağlantı kapanmışsa sessizce yok sayar.</summary>
    public void Enqueue(byte[] payload) => _outbox.Writer.TryWrite(payload);

    public void CompleteOutbox() => _outbox.Writer.TryComplete();

    public async Task RunSendLoopAsync(CancellationToken cancellationToken)
    {
        await foreach (var payload in _outbox.Reader.ReadAllAsync(cancellationToken))
        {
            if (_socket.State != WebSocketState.Open)
            {
                return;
            }

            await _socket.SendAsync(payload, WebSocketMessageType.Text, endOfMessage: true, cancellationToken);
        }
    }

    /// <summary>Yeni eklenen desenleri döndürür (zaten kayıtlı olanlar hariç).</summary>
    public List<string> Subscribe(IEnumerable<string> patterns)
    {
        var added = new List<string>();
        lock (_subscriptionLock)
        {
            foreach (var pattern in patterns)
            {
                if (!_subscriptions.Contains(pattern))
                {
                    _subscriptions.Add(pattern);
                    added.Add(pattern);
                }
            }
        }

        return added;
    }

    public void Unsubscribe(IEnumerable<string> patterns)
    {
        lock (_subscriptionLock)
        {
            foreach (var pattern in patterns)
            {
                _subscriptions.Remove(pattern);
            }
        }
    }

    public bool IsSubscribed(string topic)
    {
        lock (_subscriptionLock)
        {
            foreach (var pattern in _subscriptions)
            {
                if (TopicPattern.Matches(pattern, topic))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
