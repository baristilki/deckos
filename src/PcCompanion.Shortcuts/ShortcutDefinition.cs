using System.Text.Json;

namespace PcCompanion.Shortcuts;

/// <summary>
/// config/settings.json → "shortcuts" dizisinin bir öğesi. Tablet yalnızca <see cref="Id"/> gönderir;
/// neyin çalışacağı PC'de tanımlıdır (eşleştirilmiş bir cihaz bile keyfi program çalıştıramaz).
/// </summary>
public sealed class ShortcutDefinition
{
    public string Id { get; set; } = "";

    public string? Name { get; set; }

    /// <summary>İstemcideki ikon adı (ör. "steam", "browser", "keyboard").</summary>
    public string? Icon { get; set; }

    /// <summary>"app" (program/dosya), "uri" (steam://...), "url" (https://...), "keys" (tuş makrosu), "text" (metin yaz).</summary>
    public string Type { get; set; } = "app";

    /// <summary>app/uri/url için yol veya adres.</summary>
    public string? Target { get; set; }

    public string? Args { get; set; }

    public string? WorkingDir { get; set; }

    /// <summary>
    /// keys için: "Ctrl+Shift+Esc" ya da adımlar dizisi:
    /// ["Ctrl+C", { "delay": 100 }, "Ctrl+V", { "text": "merhaba" }]
    /// </summary>
    public JsonElement Keys { get; set; }

    /// <summary>text için yazılacak metin.</summary>
    public string? Text { get; set; }
}

/// <summary>config/settings.json → "discord".</summary>
public sealed class DiscordOptions
{
    /// <summary>Discord → Ayarlar → Tuş Atamaları'nda "Sesi Kapat/Aç" için atanmış kısayol.</summary>
    public string MuteHotkey { get; set; } = "Ctrl+Shift+M";

    /// <summary>Discord'da "Sağırlaştır" için atanmış kısayol.</summary>
    public string DeafenHotkey { get; set; } = "Ctrl+Shift+D";
}
