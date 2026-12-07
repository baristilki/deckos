namespace DeckOS.Core.Messaging;

/// <summary>Bir topic'i şu an izleyen bağlı cihaz var mı: pahalı okumalar yalnız ekranda gösterilirken yapılsın.</summary>
public interface ITopicWatchers
{
    bool HasSubscriber(string topic);
}
