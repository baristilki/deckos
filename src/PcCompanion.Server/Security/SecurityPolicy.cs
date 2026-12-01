using PcCompanion.Core.Settings;
using PcCompanion.Server.Hub;

namespace PcCompanion.Server.Security;

/// <summary>Bir bağlantının ne yapabileceği. Ayarlar settings.json → "security", kaydedince güncellenir.</summary>
public sealed class SecurityPolicy
{
    private volatile SecurityOptions _options;

    public SecurityPolicy(ISettingsStore settings)
    {
        _options = settings.Get<SecurityOptions>("security");
        settings.Changed += (_, _) => _options = settings.Get<SecurityOptions>("security");
    }

    public bool RequirePairing => _options.RequirePairing;

    public bool GuestView => _options.AllowGuestView;

    /// <summary>Topic'lere abone olup veri görebilir mi.</summary>
    public bool CanView(ClientConnection client) => CanCommand(client) || _options.AllowGuestView;

    /// <summary>Komut gönderebilir mi (medya, program, tuş...).</summary>
    public bool CanCommand(ClientConnection client) =>
        client.IsTrusted || client.IsAuthenticated || !_options.RequirePairing;
}
