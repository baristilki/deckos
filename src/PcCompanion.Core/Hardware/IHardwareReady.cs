namespace PcCompanion.Core.Hardware;

/// <summary>
/// Sensör altyapısı (LibreHardwareMonitor) açılışını bitirdiğinde tamamlanır.
/// Anakart çiplerini tarayan başka araçlar (OpenRGB) bundan sonra başlatılmalı: aynı anda taranırsa
/// LHM anakart sensör çipini (fanlar, anakart sıcaklıkları) bulamayabiliyor.
/// </summary>
public interface IHardwareReady
{
    Task WhenReady { get; }
}
