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
}
