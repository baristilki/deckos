namespace PcCompanion.Core.Messaging;

/// <summary>
/// Modüllerin istemcilere veri yayınladığı tek nokta.
/// Yayınlanan nesne değiştirilmemeli: her yayında yeni bir anlık görüntü verin.
/// </summary>
public interface IEventBus
{
    /// <summary>Son durumu saklar ve abonelere yayınlar. Yeni abone bu değeri hemen alır.</summary>
    void PublishState(string topic, object data);

    /// <summary>Saklanmayan, anlık olay (ör. "tuşa basıldı").</summary>
    void Publish(string topic, object data);

    bool TryGetState(string topic, out object? data);

    IReadOnlyCollection<string> StateTopics { get; }
}
