namespace PcCompanion.Core.Settings;

/// <summary>
/// config/settings.json'a modüllerin erişimi. Dosya kaydedilince <see cref="Changed"/> tetiklenir.
/// Her modül kendi bölümünü okur (ör. "weather").
/// </summary>
public interface ISettingsStore
{
    /// <summary>Bölümü T'ye çevirir. Bölüm yoksa veya okunamıyorsa varsayılan değerli yeni T.</summary>
    T Get<T>(string section) where T : class, new();

    /// <summary>Dosya yeniden okunduktan sonra (thread pool'dan) çağrılır.</summary>
    event EventHandler? Changed;
}
