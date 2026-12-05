using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using DeckOS.Core.Settings;

namespace DeckOS.Server.Desktop;

/// <summary>
/// Yerel ağda "deckos.local" adını bu bilgisayarın IP'sine çözer (mDNS / Bonjour, RFC 6762): tablette IP yerine
/// http://deckos.local yazılır. iPhone/iPad, Mac ve Windows yerleşik destekler; Android'de sürüme göre değişir.
/// 5353 portu Windows'un kendi mDNS servisiyle paylaşılır (ReuseAddress); yalnız kendi adımıza gelen A sorularını yanıtlarız.
/// </summary>
public sealed class MdnsResponder(ISettingsStore settings, ILogger<MdnsResponder> logger) : BackgroundService
{
    private const int Port = 5353;
    private const ushort TypeA = 1;
    private const ushort TypeAny = 255;
    private const uint Ttl = 120;
    private static readonly IPAddress Group = IPAddress.Parse("224.0.0.251");

    /// <summary>Şu an yayınlanan ad (ör. "deckos.local"), kapalıysa null.</summary>
    public string? HostName { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            var name = Normalize(settings.Get<NetworkOptions>("network").Name);
            if (name is null)
            {
                HostName = null;
                await Delay(TimeSpan.FromSeconds(30), stoppingToken);
                continue;
            }

            var local = LocalAddresses();
            if (local.Count == 0)
            {
                await Delay(TimeSpan.FromSeconds(10), stoppingToken);
                continue;
            }

            try
            {
                using var socket = Open(local);
                HostName = name;
                if (failures > 0 || !_announced)
                {
                    logger.LogInformation("Yerel ağ adı: http://{Name} ({Addresses})", name, string.Join(", ", local.Select(l => l.Address)));
                    _announced = true;
                }

                failures = 0;
                await ServeAsync(socket, name, local, stoppingToken);
            }
            catch (SocketException ex)
            {
                HostName = null;
                if (failures++ == 0)
                {
                    logger.LogWarning("Yerel ağ adı (mDNS) başlatılamadı: {Message}", ex.Message);
                }

                await Delay(TimeSpan.FromSeconds(Math.Min(60, 5 * failures)), stoppingToken);
            }
        }
    }

    private bool _announced;

    private static async Task Delay(TimeSpan time, CancellationToken ct)
    {
        try
        {
            await Task.Delay(time, ct);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>"DeckOS" / "deckos.local" → "deckos.local". Geçersizse null.</summary>
    internal static string? Normalize(string? name)
    {
        var n = (name ?? "").Trim().TrimEnd('.').ToLowerInvariant();
        if (n.EndsWith(".local", StringComparison.Ordinal))
        {
            n = n[..^6];
        }

        if (n.Length is 0 or > 63 || !n.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-') || n[0] == '-' || n[^1] == '-')
        {
            return null;
        }

        return n + ".local";
    }

    private sealed record LocalAddress(IPAddress Address, IPAddress Mask);

    private static List<LocalAddress> LocalAddresses()
    {
        var wanted = LanInfo.Addresses().ToHashSet();
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && wanted.Contains(a.Address.ToString()))
            .Select(a => new LocalAddress(a.Address, a.IPv4Mask))
            .DistinctBy(a => a.Address)
            .ToList();
    }

    private static Socket Open(List<LocalAddress> local)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            socket.Bind(new IPEndPoint(IPAddress.Any, Port));
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
            foreach (var l in local)
            {
                try
                {
                    socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(Group, l.Address));
                }
                catch (SocketException)
                {
                    // bu kartta çoklu yayın yok
                }
            }

            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task ServeAsync(Socket socket, string name, List<LocalAddress> local, CancellationToken stoppingToken)
    {
        // Ağ değişince (Wi-Fi değişti, IP yenilendi) soketi yeni adreslerle yeniden kur.
        using var changed = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        NetworkAddressChangedEventHandler onChange = (_, _) => changed.CancelAfter(TimeSpan.FromSeconds(3));
        EventHandler onSettings = (_, _) =>
        {
            if (Normalize(settings.Get<NetworkOptions>("network").Name) != name)
            {
                changed.Cancel();
            }
        };
        NetworkChange.NetworkAddressChanged += onChange;
        settings.Changed += onSettings;
        try
        {
            await Announce(socket, name, local);
            var buffer = new byte[9000];
            while (!changed.IsCancellationRequested)
            {
                SocketReceiveFromResult received;
                try
                {
                    received = await socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), changed.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionReset or SocketError.MessageSize)
                {
                    continue;
                }

                if (received.RemoteEndPoint is not IPEndPoint from)
                {
                    continue;
                }

                var query = Parse(buffer.AsSpan(0, received.ReceivedBytes), name);
                if (query is not { } q)
                {
                    continue;
                }

                // Soran cihazla aynı alt ağdaki adres; bulunamazsa hepsi.
                var addresses = local.Where(l => SameSubnet(l, from.Address)).Select(l => l.Address).ToList();
                if (addresses.Count == 0)
                {
                    addresses = local.Select(l => l.Address).ToList();
                }

                try
                {
                    if (from.Port != Port)
                    {
                        // Eski tip (tek seferlik) sorgu: kimlik ve soruyla birlikte doğrudan soran porta.
                        await socket.SendToAsync(Build(name, addresses, q.Id, q.Question), from, changed.Token);
                    }
                    else
                    {
                        var answer = Build(name, addresses, 0, default);
                        if (q.Unicast)
                        {
                            await socket.SendToAsync(answer, from, changed.Token);
                        }
                        else
                        {
                            await SendMulticast(socket, answer, local.FirstOrDefault(l => SameSubnet(l, from.Address))?.Address);
                        }
                    }
                }
                catch (SocketException ex)
                {
                    logger.LogDebug("mDNS yanıtı gönderilemedi: {Message}", ex.Message);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
        finally
        {
            NetworkChange.NetworkAddressChanged -= onChange;
            settings.Changed -= onSettings;
        }
    }

    /// <summary>Açılışta kendiliğinden duyuru (RFC 6762 §8.3): önbelleği eski IP'yi tutan cihazlar güncellensin.</summary>
    private static async Task Announce(Socket socket, string name, List<LocalAddress> local)
    {
        foreach (var l in local)
        {
            try
            {
                await SendMulticast(socket, Build(name, [l.Address], 0, default), l.Address);
            }
            catch (SocketException)
            {
            }
        }
    }

    private static readonly SemaphoreSlim SendGate = new(1, 1);

    private static async Task SendMulticast(Socket socket, byte[] packet, IPAddress? via)
    {
        await SendGate.WaitAsync();
        try
        {
            if (via is not null)
            {
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, via.GetAddressBytes());
            }

            await socket.SendToAsync(packet, new IPEndPoint(Group, Port));
        }
        finally
        {
            SendGate.Release();
        }
    }

    private static bool SameSubnet(LocalAddress local, IPAddress remote)
    {
        if (remote.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var a = BinaryPrimitives.ReadUInt32BigEndian(local.Address.GetAddressBytes());
        var m = BinaryPrimitives.ReadUInt32BigEndian(local.Mask.GetAddressBytes());
        var r = BinaryPrimitives.ReadUInt32BigEndian(remote.GetAddressBytes());
        return (a & m) == (r & m);
    }

    internal readonly record struct Query(ushort Id, bool Unicast, ReadOnlyMemory<byte> Question);

    /// <summary>Bizim adımız için A (ya da ANY) sorusu içeren bir sorguysa döner.</summary>
    internal static Query? Parse(ReadOnlySpan<byte> packet, string name)
    {
        if (packet.Length < 12)
        {
            return null;
        }

        var id = BinaryPrimitives.ReadUInt16BigEndian(packet);
        var flags = BinaryPrimitives.ReadUInt16BigEndian(packet[2..]);
        if ((flags & 0x8000) != 0 || (flags & 0x7800) != 0)
        {
            return null; // yanıt ya da standart olmayan sorgu
        }

        var count = BinaryPrimitives.ReadUInt16BigEndian(packet[4..]);
        var offset = 12;
        for (var i = 0; i < count; i++)
        {
            var start = offset;
            if (!ReadName(packet, ref offset, out var qname) || offset + 4 > packet.Length)
            {
                return null;
            }

            var type = BinaryPrimitives.ReadUInt16BigEndian(packet[offset..]);
            var cls = BinaryPrimitives.ReadUInt16BigEndian(packet[(offset + 2)..]);
            offset += 4;
            if ((cls & 0x7FFF) == 1 && type is TypeA or TypeAny && qname.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                // Eski tip yanıtta soru tekrarlanır: sıkıştırmasız biçimde yeniden yazılır.
                var question = new List<byte>(EncodeName(name)) { 0, (byte)TypeA, 0, 1 };
                return new Query(id, (cls & 0x8000) != 0, question.ToArray());
            }

            if (offset <= start)
            {
                return null;
            }
        }

        return null;
    }

    private static bool ReadName(ReadOnlySpan<byte> packet, ref int offset, out string name)
    {
        var sb = new StringBuilder();
        var pos = offset;
        var jumped = false;
        for (var hops = 0; hops < 32; hops++)
        {
            if (pos >= packet.Length)
            {
                break;
            }

            var len = packet[pos];
            if (len == 0)
            {
                if (!jumped)
                {
                    offset = pos + 1;
                }

                name = sb.ToString();
                return true;
            }

            if ((len & 0xC0) == 0xC0)
            {
                if (pos + 1 >= packet.Length)
                {
                    break;
                }

                if (!jumped)
                {
                    offset = pos + 2;
                }

                jumped = true;
                pos = ((len & 0x3F) << 8) | packet[pos + 1];
                continue;
            }

            if ((len & 0xC0) != 0 || pos + 1 + len > packet.Length)
            {
                break;
            }

            if (sb.Length > 0)
            {
                sb.Append('.');
            }

            sb.Append(Encoding.ASCII.GetString(packet.Slice(pos + 1, len)));
            pos += 1 + len;
        }

        name = "";
        return false;
    }

    private static byte[] EncodeName(string name)
    {
        var bytes = new List<byte>();
        foreach (var label in name.Split('.'))
        {
            bytes.Add((byte)label.Length);
            bytes.AddRange(Encoding.ASCII.GetBytes(label));
        }

        bytes.Add(0);
        return bytes.ToArray();
    }

    internal static byte[] Build(string name, IReadOnlyList<IPAddress> addresses, ushort id, ReadOnlyMemory<byte> question)
    {
        var legacy = !question.IsEmpty;
        var packet = new List<byte>(64);
        void U16(int v)
        {
            packet.Add((byte)(v >> 8));
            packet.Add((byte)v);
        }

        U16(id);
        U16(0x8400); // yanıt + yetkili
        U16(legacy ? 1 : 0);
        U16(addresses.Count);
        U16(0);
        U16(0);
        if (legacy)
        {
            packet.AddRange(question.ToArray());
        }

        var encoded = EncodeName(name);
        foreach (var ip in addresses)
        {
            packet.AddRange(encoded);
            U16(TypeA);
            U16(legacy ? 0x0001 : 0x8001); // IN, önbelleği temizle (eski tip sorguda bayrak yok)
            var ttl = legacy ? 10u : Ttl;
            packet.Add((byte)(ttl >> 24));
            packet.Add((byte)(ttl >> 16));
            packet.Add((byte)(ttl >> 8));
            packet.Add((byte)ttl);
            U16(4);
            packet.AddRange(ip.GetAddressBytes());
        }

        return packet.ToArray();
    }
}
