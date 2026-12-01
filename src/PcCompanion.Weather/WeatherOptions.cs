namespace PcCompanion.Weather;

/// <summary>config/settings.json → "weather" bölümü.</summary>
public sealed class WeatherOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>İlçe veya şehir adı, ör. "Beylikdüzü". Koordinat verilmişse yalnızca görünen ad.</summary>
    public string Location { get; set; } = "İstanbul";

    /// <summary>İsteğe bağlı: ad aramak yerine doğrudan koordinat.</summary>
    public double? Latitude { get; set; }

    public double? Longitude { get; set; }

    /// <summary>Yenileme aralığı (dakika). 5'in altı 5'e yükseltilir.</summary>
    public int RefreshMinutes { get; set; } = 15;
}
