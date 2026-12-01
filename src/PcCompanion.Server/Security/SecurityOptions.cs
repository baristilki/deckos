namespace PcCompanion.Server.Security;

/// <summary>config/settings.json → "security".</summary>
public sealed class SecurityOptions
{
    /// <summary>Komutlar (medya, program başlatma, tuş gönderme...) için eşleştirme şart.</summary>
    public bool RequirePairing { get; set; } = true;

    /// <summary>Eşleştirilmemiş cihazlar sensör, medya bilgisi gibi verileri görebilir (yalnız izleme).</summary>
    public bool AllowGuestView { get; set; } = true;
}
