using System.Collections.Concurrent;
using PcCompanion.Core.Messaging;

namespace PcCompanion.Server.Hub;

public sealed class EventBus(ConnectionManager connections, TimeProvider time) : IEventBus
{
    private readonly ConcurrentDictionary<string, StateEntry> _state = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> StateTopics => _state.Keys.Order(StringComparer.Ordinal).ToArray();

    public void PublishState(string topic, object data)
    {
        var ts = time.GetUtcNow().ToUnixTimeMilliseconds();
        _state[topic] = new StateEntry(data, ts);
        Broadcast(topic, data, ts);
    }

    public void Publish(string topic, object data) =>
        Broadcast(topic, data, time.GetUtcNow().ToUnixTimeMilliseconds());

    public bool TryGetState(string topic, out object? data)
    {
        if (_state.TryGetValue(topic, out var entry))
        {
            data = entry.Data;
            return true;
        }

        data = null;
        return false;
    }

    /// <summary>Yeni abone olan istemciye gönderilecek saklı durum mesajları (retained = true).</summary>
    public IEnumerable<byte[]> SerializeRetained(IReadOnlyCollection<string> patterns)
    {
        foreach (var (topic, entry) in _state)
        {
            foreach (var pattern in patterns)
            {
                if (TopicPattern.Matches(pattern, topic))
                {
                    yield return ProtocolJson.Serialize(new EventMessage(topic, entry.Ts, Retained: true, entry.Data));
                    break;
                }
            }
        }
    }

    private void Broadcast(string topic, object data, long ts) =>
        connections.Broadcast(topic, () => ProtocolJson.Serialize(new EventMessage(topic, ts, Retained: false, data)));

    private sealed record StateEntry(object Data, long Ts);
}
