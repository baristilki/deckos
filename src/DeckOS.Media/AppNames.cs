namespace DeckOS.Media;

/// <summary>GSMTC uygulama kimliğini (AppUserModelId / exe adı) okunur ada çevirir.</summary>
public static class AppNames
{
    /// <summary>
    /// Medya oturumunun ses karıştırıcıdaki işlem adı tahmini (küçük harf, .exe'siz): "chrome", "spotify"...
    /// Yalnız o programın sesini kapatmak için kullanılır.
    /// </summary>
    public static string? ProcessName(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
        {
            return null;
        }

        var id = appId.ToLowerInvariant();
        if (id.Contains("spotify")) return "spotify";
        if (id.Contains("msedge")) return "msedge";
        if (id.Contains("chrome")) return "chrome";
        if (id.Contains("firefox") || id == "308046b0af4a39cb") return "firefox";
        if (id.Contains("opera")) return "opera";
        if (id.Contains("brave")) return "brave";
        if (id.Contains("vlc")) return "vlc";
        if (id.Contains("zunemusic") || id.Contains("media.player")) return "microsoft.media.player";

        var name = id;
        var bang = name.IndexOf('!');
        if (bang > 0) name = name[..bang];
        var slash = name.LastIndexOfAny(['\\', '/']);
        if (slash >= 0) name = name[(slash + 1)..];
        if (name.EndsWith(".exe", StringComparison.Ordinal)) name = name[..^4];
        return name.Length > 0 ? name : null;
    }

    public static string? Friendly(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
        {
            return null;
        }

        var id = appId.ToLowerInvariant();
        if (id.Contains("spotify")) return "Spotify";
        if (id.Contains("chrome")) return "Chrome";
        if (id.Contains("msedge")) return "Edge";
        if (id.Contains("firefox") || id == "308046b0af4a39cb") return "Firefox";
        if (id.Contains("opera")) return "Opera";
        if (id.Contains("brave")) return "Brave";
        if (id.Contains("zunemusic") || id.Contains("media.player")) return "Medya Oynatıcı";
        if (id.Contains("vlc")) return "VLC";
        if (id.Contains("applemusic") || id.Contains("itunes")) return "Apple Music";
        if (id.Contains("deezer")) return "Deezer";
        if (id.Contains("tidal")) return "TIDAL";
        if (id.Contains("youtube")) return "YouTube";

        // "Uygulama.exe" ya da "Yayıncı.Uygulama_xxx!App" → "Uygulama"
        var name = appId;
        var bang = name.IndexOf('!');
        if (bang > 0) name = name[..bang];
        var underscore = name.IndexOf('_');
        if (underscore > 0) name = name[..underscore];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        var dot = name.LastIndexOf('.');
        if (dot >= 0 && dot < name.Length - 1) name = name[(dot + 1)..];
        return name;
    }
}
