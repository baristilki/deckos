namespace PcCompanion.Hardware.Sensors;

/// <summary>appsettings.json → "Sensors" bölümü.</summary>
public sealed class SensorOptions
{
    /// <summary>Okuma aralığı (ms). 250'nin altı 250'ye yükseltilir.</summary>
    public int IntervalMs { get; set; } = 1000;

    public bool Cpu { get; set; } = true;
    public bool Gpu { get; set; } = true;
    public bool Memory { get; set; } = true;
    public bool Motherboard { get; set; } = true;
    public bool Controller { get; set; } = true;
    public bool Network { get; set; } = true;

    /// <summary>
    /// Yalnızca açık ve IPv4 adresi olan ağ kartları. Kapalıysa Windows'un sanal adaptörleri ve
    /// filtre sürücüleri (QoS, WFP...) dahil her şey gelir; bu katalogu onlarca kat büyütebilir.
    /// </summary>
    public bool ActiveNetworkOnly { get; set; } = true;
    public bool Storage { get; set; } = true;
    public bool Psu { get; set; } = true;
    public bool Battery { get; set; } = false;
}
