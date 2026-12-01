namespace PcCompanion.Core.Lighting;

/// <param name="Name">Işıklar sayfasında görünen benzersiz ad.</param>
/// <param name="Type">Cihaz tipi (ör. "Fan").</param>
/// <param name="Leds">LED sayısı.</param>
public sealed record ExternalLight(string Name, string Type, int Leds);

/// <summary>
/// OpenRGB dışındaki ışıklı cihazlar (Lian Li kablosuz fanlar). RgbService bunları diğer cihazlarla aynı
/// listede gösterir; durum (açık/renk/parlaklık/efekt) RgbService'te saklanır, burada uygulanır.
/// Efektler "static" ve yazılım efekti adlarıdır ("sw:breathing", "sw:spectrum", "sw:rainbow", "sw:wave").
/// </summary>
public interface IExternalLights
{
    IReadOnlyList<ExternalLight> Lights { get; }

    /// <summary>Cihaz listesi değişti (bağlandı / koptu).</summary>
    event Action? Changed;

    /// <summary>
    /// Cihazın efekt saati (saniye) — varsa tüm yazılım efektleri bu saate göre çizilir ki her cihaz aynı anda
    /// aynı renkte olsun (Lian Li fanları animasyon karesini ana alıcının saatinden hesaplar). Yoksa null.
    /// </summary>
    double? EffectClockSeconds { get; }

    /// <summary>
    /// Işığı ayarlar; uygulama arka planda (cihaz kuyruğu) yapılır.
    /// <paramref name="speed"/>: efekt hızı çarpanı (1 = normal; dönüş süresi 1/hız).
    /// </summary>
    void Apply(string name, bool on, string color, int brightness, string effect, double speed);
}

/// <summary>
/// Yazılım efektlerinin ortak tanımı: her cihaz (OpenRGB ya da Lian Li) aynı süre ve aynı formülle çizer,
/// ortak saat de aynıysa hepsi senkron olur. Evre p = (saat / süre) mod 1.
/// </summary>
public static class LightEffects
{
    /// <summary>Normal hızda bir tam dönüşün süresi (saniye).</summary>
    public static double PeriodSeconds(string effect) => effect switch
    {
        "sw:breathing" => 4.0,
        "sw:spectrum" => 12.0,
        "sw:rainbow" => 3.0,
        "sw:wave" => 2.5,
        _ => 5.0,
    };

    /// <summary>Gökkuşağı ve dalgada bir renk turunun kaç LED'e yayıldığı (fan halkası 40 LED).</summary>
    public const int LedsPerCycle = 40;

    /// <summary>
    /// Bir LED'in rengi (0–255). position: cihazdaki sıra (bölge/fan içinde), phase: 0–1 evre.
    /// </summary>
    public static (double R, double G, double B) Color(
        string effect, double r, double g, double b, double brightness, int position, double phase, int ledsPerCycle = LedsPerCycle)
    {
        switch (effect)
        {
            case "sw:breathing":
            {
                var level = brightness * (0.08 + 0.92 * (0.5 - 0.5 * Math.Cos(phase * 2 * Math.PI)));
                return (r * level, g * level, b * level);
            }

            case "sw:spectrum":
                return Hsv(phase * 360, brightness);
            case "sw:rainbow":
                return Hsv((phase + (double)position / ledsPerCycle) * 360, brightness);
            case "sw:wave":
            {
                var level = brightness * (0.12 + 0.88 * (0.5 + 0.5 * Math.Sin((phase + (double)position / ledsPerCycle) * 2 * Math.PI)));
                return (r * level, g * level, b * level);
            }

            default:
                return (r * brightness, g * brightness, b * brightness);
        }
    }

    public static (double R, double G, double B) Hsv(double hue, double value)
    {
        hue = ((hue % 360) + 360) % 360;
        var x = 1 - Math.Abs(hue / 60 % 2 - 1);
        var (r, g, b) = (int)(hue / 60) switch
        {
            0 => (1.0, x, 0.0),
            1 => (x, 1.0, 0.0),
            2 => (0.0, 1.0, x),
            3 => (0.0, x, 1.0),
            4 => (x, 0.0, 1.0),
            _ => (1.0, 0.0, x),
        };
        return (r * 255 * value, g * 255 * value, b * 255 * value);
    }
}
