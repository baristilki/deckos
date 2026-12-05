namespace DeckOS.Server;

/// <summary>appsettings.json → "Server" bölümü.</summary>
public sealed class ServerOptions
{
    /// <summary>0.0.0.0 = tüm ağ arayüzleri (Wi-Fi istemcileri için gerekli).</summary>
    public string Urls { get; set; } = "http://0.0.0.0:8770";

    /// <summary>80 portu boşsa onu da dinle: http://deckos.local port yazmadan açılır.</summary>
    public bool Port80 { get; set; } = true;

    /// <summary>Statik web istemcisi klasörü. Boşsa çalıştırılabilir dosyadan yukarı doğru "web" klasörü aranır.</summary>
    public string? WebRoot { get; set; }

    /// <summary>layout.json gibi kullanıcı dosyalarının klasörü. Boşsa yukarı doğru "config" klasörü aranır.</summary>
    public string? ConfigDir { get; set; }

    /// <summary>İstemciden gelen tek mesajın üst sınırı (byte).</summary>
    public int MaxMessageBytes { get; set; } = 64 * 1024;

    /// <summary>
    /// localhost ve USB (adb reverse) bağlantıları eşleştirmesiz yetkili sayılsın mı.
    /// Eşleştirme akışını PC'nin kendisinden test etmek için false yapılabilir.
    /// </summary>
    public bool TrustLoopback { get; set; } = true;

    /// <summary>Bağlantı başına gönderim kuyruğu. Dolunca en eski mesaj düşer.</summary>
    public int SendQueueCapacity { get; set; } = 64;
}
