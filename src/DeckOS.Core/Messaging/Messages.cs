using System.Text.Json.Serialization;

namespace DeckOS.Core.Messaging;

// Sunucu -> istemci mesajları. Alanlar docs/protocol.md ile birebir.

public sealed record ServerIdentity(string Name, string Version, string Machine, bool Elevated);

/// <param name="Required">Komutlar için eşleştirme gerekiyor mu.</param>
/// <param name="Trusted">Bu bağlantı PC'nin kendisinden (localhost / adb reverse): eşleştirmesiz tam yetki.</param>
/// <param name="GuestView">Eşleştirilmemiş cihaz verileri görebilir mi.</param>
public sealed record AuthInfo(bool Required, bool Trusted, bool GuestView);

public sealed record HelloMessage(ServerIdentity Server, IReadOnlyCollection<string> Topics, AuthInfo Auth)
{
    [JsonPropertyOrder(-2)] public string Type => "hello";
    [JsonPropertyOrder(-1)] public int V => ProtocolJson.Version;

    /// <summary>
    /// Web dosyalarının parmak izi: yeniden bağlanınca değişmişse panel sayfayı yeniler
    /// (tablet günlerce açık kalır; güncellemeden sonra eski JavaScript'le kalmasın).
    /// </summary>
    public string? Web { get; init; }

    /// <summary>Sunucu saati (unix ms): istemci kendi saatiyle farkını hesaplar.</summary>
    public long Time { get; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}

public sealed record EventMessage(string Topic, long Ts, bool Retained, object? Data)
{
    [JsonPropertyOrder(-1)] public string Type => "event";
}

public sealed record ErrorInfo(string Code, string Message);

public sealed record ResultMessage(string? Id, bool Ok, object? Data, ErrorInfo? Error)
{
    [JsonPropertyOrder(-1)] public string Type => "result";
}

public sealed record PongMessage(long Ts)
{
    [JsonPropertyOrder(-1)] public string Type => "pong";
}

/// <summary>"auth" mesajının cevabı. Ok=false ise istemci token'ını silmeli.</summary>
public sealed record AuthResultMessage(bool Ok, string? Device)
{
    [JsonPropertyOrder(-1)] public string Type => "auth";
}

/// <summary>Eşleştirme durumu: "pending" (kod PC'de gösterildi), "paired" (Token dolu), "failed".</summary>
public sealed record PairMessage(string State, string? Token = null, string? Device = null, string? Reason = null, long? ExpiresAt = null)
{
    [JsonPropertyOrder(-1)] public string Type => "pair";
}

/// <summary>
/// Yalnızca PC'nin kendisindeki (güvenilir) bağlantılara: bekleyen eşleştirme kodları.
/// Asla topic olarak yayınlanmaz — ağdaki bir istemci kodu okuyamamalı.
/// </summary>
public sealed record PairingNoticeMessage(IReadOnlyList<PairingNoticeItem> Pending)
{
    [JsonPropertyOrder(-1)] public string Type => "pairing";
}

/// <param name="Id">İsteyen bağlantı: PC'deki panel "İzin ver" ile kodsuz onaylar.</param>
public sealed record PairingNoticeItem(string Device, string Remote, string Code, long ExpiresAt, string Id);

/// <summary>Komut dışı bir istemci mesajı işlenemediğinde gönderilir.</summary>
public sealed record ErrorMessage(string Code, string Message)
{
    [JsonPropertyOrder(-1)] public string Type => "error";
}
