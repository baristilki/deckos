using System.Collections.Concurrent;
using System.Security.Cryptography;
using DeckOS.Core.Messaging;
using DeckOS.Server.Hub;

namespace DeckOS.Server.Security;

/// <summary>
/// Cihaz eşleştirme. Tablet açılınca kendiliğinden "pair.request" gönderir → PC'de Windows bildirimi çıkar.
///  a) Bildirime (ya da PC'deki paneldeki "İzin ver"e) tıklanır → cihaz kod yazmadan onaylanır.
///  b) Ya da bildirimdeki 6 haneli kod tablete yazılır → "pair.confirm".
/// Kod ve onay yalnız PC'nin kendisinde görünür; ağa ASLA gönderilmez.
/// Kod 2 dakika geçerli, yalnız isteyen bağlantı için, en fazla 5 yanlış deneme.
/// </summary>
public sealed class PairingService(DeviceRegistry devices, ConnectionManager connections, ILogger<PairingService> logger)
{
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(2);
    private const int MaxAttempts = 5;

    private readonly ConcurrentDictionary<string, Pending> _pending = new();

    /// <summary>Yeni istek (bağlantı kimliği, ad, adres, kod): tepsi simgesi Windows bildirimi olarak gösterir.</summary>
    public event Action<string, string, string, string>? CodeIssued;

    /// <summary>Cihaz eşleşti (ad): tepsi bildirimi için.</summary>
    public event Action<string>? Paired;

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
        CodeIssued?.Invoke(client.Id, name, client.Remote, code);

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
        return Complete(client, pending);
    }

    /// <summary>PC'den onay (bildirime tıklama / paneldeki "İzin ver"): kod yazılmadan eşleştirir.</summary>
    public bool Approve(string clientId)
    {
        if (!_pending.TryRemove(clientId, out var pending))
        {
            return false;
        }

        BroadcastNotice();
        if (pending.Expires < DateTimeOffset.UtcNow || connections.Find(clientId) is not { } client)
        {
            logger.LogInformation("Onaylanamadı: {Name} isteği zaman aşımına uğradı ya da bağlantı kapandı", pending.Name);
            return false;
        }

        logger.LogInformation("Eşleştirme PC'den onaylandı: {Name} ({Remote})", pending.Name, pending.Remote);
        client.Enqueue(ProtocolJson.Serialize(Complete(client, pending)));
        return true;
    }

    private PairMessage Complete(ClientConnection client, Pending pending)
    {
        var token = devices.Register(pending.Name, client.Remote);
        client.Authenticate(pending.Name);
        Paired?.Invoke(pending.Name);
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
        return _pending
            .Where(p => p.Value.Expires > now)
            .Select(p => new PairingNoticeItem(p.Value.Name, p.Value.Remote, p.Value.Code, p.Value.Expires.ToUnixTimeMilliseconds(), p.Key))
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
