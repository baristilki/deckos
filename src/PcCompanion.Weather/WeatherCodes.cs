namespace PcCompanion.Weather;

/// <summary>WMO hava kodları → Türkçe açıklama ve istemcideki ikon anahtarı.</summary>
public static class WeatherCodes
{
    public static (string Condition, string Icon) Describe(int code, bool isDay) => code switch
    {
        0 => ("Açık", isDay ? "clear-day" : "clear-night"),
        1 => ("Çoğunlukla açık", isDay ? "clear-day" : "clear-night"),
        2 => ("Parçalı bulutlu", isDay ? "partly-day" : "partly-night"),
        3 => ("Kapalı", "cloudy"),
        45 or 48 => ("Sisli", "fog"),
        51 or 53 or 55 => ("Çiseleme", "drizzle"),
        56 or 57 => ("Dondurucu çiseleme", "drizzle"),
        61 => ("Hafif yağmur", "rain"),
        63 => ("Yağmurlu", "rain"),
        65 => ("Şiddetli yağmur", "rain"),
        66 or 67 => ("Dondurucu yağmur", "rain"),
        71 => ("Hafif kar", "snow"),
        73 => ("Karlı", "snow"),
        75 => ("Yoğun kar", "snow"),
        77 => ("Kar taneleri", "snow"),
        80 => ("Hafif sağanak", "rain"),
        81 => ("Sağanak", "rain"),
        82 => ("Şiddetli sağanak", "rain"),
        85 or 86 => ("Kar sağanağı", "snow"),
        95 => ("Gök gürültülü fırtına", "thunder"),
        96 or 99 => ("Dolulu fırtına", "thunder"),
        _ => ("Bilinmiyor", "cloudy"),
    };
}
