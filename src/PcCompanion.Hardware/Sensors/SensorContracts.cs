namespace PcCompanion.Hardware.Sensors;

// "sensors.catalog" ve "sensors.values" topic'lerinin içeriği (docs/protocol.md).

public sealed record HardwareDescriptor(string Id, string Name, string Type, string? Parent);

public sealed record SensorDescriptor(string Id, string Hw, string Name, string Type, string Unit);

/// <summary>
/// Düşük seviye donanım erişimi için gereken çekirdek sürücüsü (LHM 0.9.5+: PawnIO).
/// Kurulu değilse CPU sıcaklığı, saat, voltaj ve anakart fanları okunamaz — yönetici olsa bile.
/// </summary>
public sealed record SensorDriver(string Name, bool Installed);

public sealed record SensorCatalog(
    int Rev,
    IReadOnlyList<HardwareDescriptor> Hardware,
    IReadOnlyList<SensorDescriptor> Sensors,
    SensorDriver Driver);

/// <summary><c>V[i]</c>, katalogdaki <c>Sensors[i]</c> değeri; okunamayan değer null.</summary>
public sealed record SensorValues(int Rev, double?[] V);

public static class SensorTopics
{
    public const string Catalog = "sensors.catalog";
    public const string Values = "sensors.values";
}
