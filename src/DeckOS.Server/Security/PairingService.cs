using System.Collections.Concurrent;
using System.Security.Cryptography;
using DeckOS.Core.Messaging;
using DeckOS.Server.Hub;

namespace DeckOS.Server.Security;

/// <summary>
/// Tek seferlik 6 haneli kodla eşleştirme.
///  1. Tablet "pair.request" gönderir → kod üretilir; sunucu konsoluna/loguna ve PC'nin kendi
///     tarayıcısındaki panele (güvenilir bağlantılar) gösterilir. Ağa ASLA gönderilmez.
///  2. Kullanıcı kodu tablete yazar → "pair.confirm" → cihaz token'ı verilir.
/// Kod 2 dakika geçerli, yalnız isteyen bağlantı için, en fazla 5 yanlış deneme.
/// </summary>
public sealed class PairingService(DeviceRegistry devices, ConnectionManager connections, ILogger<PairingService> logger)
{
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(2);
    private const int MaxAttempts = 5;

    private readonly ConcurrentDictionary<string, Pending> _pending = new();

    /// <summary>Yeni kod üretildi (ad, adres, kod): tepsi simgesi Windows bildirimi olarak gösterir.</summary>
    public event Action<string, string, string>? CodeIssued;

    public PairMessage Request(ClientConnection client, string? requestedName)
    {
        var name = Sanitize(requestedName) ?? "Cihaz";
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var expires = DateTimeOffset.UtcNow + CodeLifetime;
        _pending[client.Id] = new Pending(name, client.Remote, code, expires, 0);

        // Uyarı seviyesi: konsolda ve log dosyasında öne çıksın.
        logger.LogWarning("EŞLEŞTİRME KODU: {Code}  ({Name}, {Remote}) — 2 dakika geçerli",
            code[..3] + " " + code[3..], name, client.Remote);
        BroadcastNotice();
        CodeIssued?.Invoke(name, client.Remote, code);

        return new PairMessage("pending", ExpiresAt: expires.ToUnixTimeMilliseconds());
    }

    public PairMessage Confirm(ClientConnection client, string? code)
    {
        if (!_pending.TryGetValue(client.Id, out var pending) || pending.Expires < DateTimeOffset.UtcNow)
        {
            _pending.TryRemove(client.Id, out _);
            BroadcastNotice();
            return new PairMessage("failed", Reason: "Kodun süresi doldu, yeniden isteyin.");
        }

        var normalized = new string((code ?? string.Empty).Where(char.IsDigit).ToArray());
        if (!CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(normalized.PadRight(6)),
                System.Text.Encoding.ASCII.GetBytes(pending.Code)))
        {
            var attempts = pending.Attempts + 1;
            if (attempts >= MaxAttempts)
            {
                _pending.TryRemove(client.Id, out _);
                BroadcastNotice();
                logger.LogWarning("Eşleştirme iptal: çok fazla yanlış kod ({Remote})", client.Remote);
                return new PairMessage("failed", Reason: "Çok fazla yanlış deneme, yeniden isteyin.");
            }

            _pending[client.Id] = pending with { Attempts = attempts };
            return new PairMessage("failed", Reason: "Kod yanlış.");
        }

        _pending.TryRemove(client.Id, out _);
        BroadcastNotice();
        var token = devices.Register(pending.Name, client.Remote);
        client.Authenticate(pending.Name);
        return new PairMessage("paired", Token: token, Device: pending.Name);
    }

    /// <summary>Bağlantı kapanınca bekleyen kodu da düşür.</summary>
    public void Forget(string clientId)
    {
        if (_pending.TryRemove(clientId, out _))
        {
            BroadcastNotice();
        }
    }

    /// <summary>Yeni bağlanan güvenilir istemciye güncel listeyi gönderir.</summary>
    public byte[] CurrentNotice() => ProtocolJson.Serialize(new PairingNoticeMessage(ActiveItems()));

    private void BroadcastNotice() => connections.SendToTrusted(CurrentNotice());

    private List<PairingNoticeItem> ActiveItems()
    {
        var now = DateTimeOffset.UtcNow;
        return _pending.Values
            .Where(p => p.Expires > now)
            .Select(p => new PairingNoticeItem(p.Name, p.Remote, p.Code, p.Expires.ToUnixTimeMilliseconds()))
            .ToList();
    }

    private static string? Sanitize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var clean = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length == 0 ? null : clean.Length > 40 ? clean[..40] : clean;
    }

    private sealed record Pending(string Name, string Remote, string Code, DateTimeOffset Expires, int Attempts);
}
