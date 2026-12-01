namespace PcCompanion.Hardware.Fans;

/// <summary>config/settings.json → "fans".</summary>
public sealed class FanOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>CPU bu sıcaklığa ulaşınca elle ayarlanmış tüm fanlar %100'e çıkar.</summary>
    public double FailsafeTemperature { get; set; } = 85;

    /// <summary>Koruma, CPU bu sıcaklığın altına inince kalkar (salınımı önlemek için ara).</summary>
    public double FailsafeRelease { get; set; } = 75;

    /// <summary>Kasa fanları için en düşük yüzde.</summary>
    public int MinPercent { get; set; } = 20;

    /// <summary>Adında "CPU" geçen başlık için en düşük yüzde.</summary>
    public int CpuMinPercent { get; set; } = 25;

    /// <summary>Adında "Pump" geçen başlık için en düşük yüzde (düşük devirde pompa soğutamaz).</summary>
    public int PumpMinPercent { get; set; } = 60;

    /// <summary>Ekran kartı fanları için en düşük yüzde.</summary>
    public int GpuMinPercent { get; set; } = 30;

    /// <summary>GPU bu sıcaklığa ulaşınca yönetilen ekran kartı fanları %100'e çıkar.</summary>
    public double GpuFailsafeTemperature { get; set; } = 85;

    public double GpuFailsafeRelease { get; set; } = 75;

    /// <summary>
    /// Sunucu kapanırken BIOS'a geri bırakılamayan (MSI NCT6687D gibi) fanların bırakılacağı yüzde (50–100).
    /// </summary>
    public int ShutdownPercent { get; set; } = 70;

    /// <summary>Dönmeyen (0 RPM, boş) başlıkları da listele.</summary>
    public bool ShowIdleHeaders { get; set; }

    /// <summary>Kullanıcının verdiği fan adları: fan kimliği → ad (ör. "lianli/beacae72ab3c" → "Ön fanlar").</summary>
    public Dictionary<string, string> Names { get; set; } = new(StringComparer.Ordinal);
}
