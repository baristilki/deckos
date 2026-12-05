namespace DeckOS.Core.Hardware;

/// <summary>
/// Windows güç ve oturum bildirimleri. Tepsi simgesinin mesaj döngüsü (SystemEvents) tetikler.
/// Uykudan (S3) dönüşte anakart, RAM ve ekran kartı ışıkları üretici ayarına döner: dinleyenler
/// kayıtlı ayarı yeniden uygular.
/// </summary>
public sealed class SystemPower
{
    /// <summary>Bilgisayar uykudan döndü (thread pool'dan çağrılır).</summary>
    public event Action? Resumed;

    /// <summary>Windows kapanıyor ya da oturum kapanıyor: kapanışta programları yeniden açma.</summary>
    public bool SessionEnding { get; private set; }

    public void RaiseResumed()
    {
        var handlers = Resumed;
        if (handlers is not null)
        {
            ThreadPool.QueueUserWorkItem(_ => handlers());
        }
    }

    public void MarkSessionEnding() => SessionEnding = true;

    /// <summary>Güncelleme kuruluyor: kapanışta durdurulan programları geri açma (yeni sürüm yine durdurur).</summary>
    public bool Updating { get; private set; }

    public void MarkUpdating() => Updating = true;
}

/// <summary>
/// Işıkları/alıcıyı ele geçiren üretici programlarını kapatır. Kapatılan programlar DeckOS kapanınca
/// (ayar açıksa) normal kullanıcı yetkisiyle yeniden açılır.
/// </summary>
public interface IAppTakeover
{
    /// <summary>Verilen adlardaki (.exe'siz) süreçleri kapatır. Kapatılan süreç sayısı.</summary>
    int StopProcesses(IEnumerable<string> names, string reason);
}
