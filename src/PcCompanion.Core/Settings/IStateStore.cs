namespace PcCompanion.Core.Settings;

/// <summary>
/// Modüllerin kalıcı çalışma durumu (kullanıcının panelden yaptığı seçimler, ör. cihaz bazında ışık ayarı).
/// settings.json'dan farklı olarak elle düzenlenmek için değil, sunucu yeniden başlayınca korunmak için.
/// config/state.json'da anahtar başına bir bölüm.
/// </summary>
public interface IStateStore
{
    /// <summary>Kayıt yoksa veya okunamıyorsa null.</summary>
    T? Get<T>(string key) where T : class;

    /// <summary>Diske hemen yazar (atomik: önce geçici dosya).</summary>
    void Set<T>(string key, T value) where T : class;
}
