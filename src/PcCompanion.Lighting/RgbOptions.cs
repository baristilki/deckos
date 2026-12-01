namespace PcCompanion.Lighting;

/// <summary>config/settings.json → "rgb".</summary>
public sealed class RgbOptions
{
    public bool Enabled { get; set; } = true;

    public string Host { get; set; } = "127.0.0.1";

    public int Port { get; set; } = 6742;

    /// <summary>OpenRGB çalışmıyorsa sunucu onu arka planda (yalnız 127.0.0.1'e açık) başlatır.</summary>
    public bool AutoStart { get; set; } = true;

    /// <summary>OpenRGB.exe yolu; boşsa kurulum klasörü, tools\openrgb ve Program Files\OpenRGB aranır.</summary>
    public string? OpenRgbPath { get; set; }

    /// <summary>Kontrol edilmeyecek cihazların adları (ör. ["G502 X PLUS"]) — adında geçen yeterli.</summary>
    public List<string> ExcludeDevices { get; set; } = [];

    /// <summary>
    /// Anakart ARGB çıkışlarının (JARGB 1, JAF...) LED sayısı. OpenRGB bunları 0 LED başlatır; 0 LED'e veri gitmez.
    /// Anahtar bölge adı ("JARGB 1") ya da "Cihaz/Bölge". Verilmeyen 0 LED'li bölgeler <see cref="DefaultZoneLeds"/> olur.
    /// </summary>
    public Dictionary<string, int> ZoneSizes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Boyutu ayarlanmamış (0 LED) ARGB bölgelerine verilecek LED sayısı. 0 = dokunma. Fazlası zararsızdır.</summary>
    public int DefaultZoneLeds { get; set; } = 60;

    /// <summary>
    /// Işıkları geri ezen üretici programlarını sunucu çalıştıkça kapat (MSI Mystic Light, Logitech G HUB...).
    /// Bu programlar Windows açılışında kendilerini yeniden başlatır.
    /// </summary>
    public bool StopConflictingApps { get; set; }

    /// <summary>Kapatılacak süreç adları (.exe'siz).</summary>
    public List<string> ConflictingApps { get; set; } = ["LEDKeeper2", "lghub_agent", "lghub_system_tray", "lghub"];
}
