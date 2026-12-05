using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace DeckOS.Server.Desktop;

/// <summary>Sunucunun 80 portunu da dinleyip dinlemediği (Program.cs'de, başlamadan önce belirlenir).</summary>
public sealed record ListenPorts(bool Http80)
{
    public static bool IsFree(int port)
    {
        try
        {
            var probe = new TcpListener(System.Net.IPAddress.Any, port);
            probe.Start();
            probe.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}

/// <summary>Tablet/telefonun bağlanacağı adresler (yerel ağdaki IPv4'ler ve deckos.local).</summary>
public sealed class LanInfo(IOptions<ServerOptions> options, ListenPorts ports, MdnsResponder mdns)
{
    public int Port { get; } = int.TryParse(Regex.Match(options.Value.Urls, @":(\d+)").Groups[1].Value, out var p) ? p : 8770;

    /// <summary>Panel adresleri, en olası olan (varsayılan ağ geçidi olan kart) önce.</summary>
    public IReadOnlyList<string> PanelUrls() => Addresses().Select(ip => $"http://{ip}:{Port}/").ToList();

    /// <summary>Ad ile adres (http://deckos.local/). mDNS çalışmıyorsa null.</summary>
    public string? NameUrl() => mdns.HostName is { } host ? (ports.Http80 ? $"http://{host}/" : $"http://{host}:{Port}/") : null;

    public string LocalUrl(string path = "/") => $"http://localhost:{Port}{path}";

    /// <summary>Sanal bağdaştırıcılar (Hyper-V, WSL, VPN) yalnız başka adres yoksa listelenir.</summary>
    public static IReadOnlyList<string> Addresses()
    {
        var all = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                        && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .Select(n => (Props: n.GetIPProperties(), Virtual: IsVirtual(n)))
            .OrderBy(n => n.Props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork) ? 0 : 1)
            .SelectMany(n => n.Props.UnicastAddresses
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254."))
                .Select(a => (Ip: a.Address.ToString(), n.Virtual)))
            .ToList();
        var real = all.Where(a => !a.Virtual).ToList();
        return (real.Count > 0 ? real : all).Select(a => a.Ip).Distinct().ToList();
    }

    /// <summary>Hyper-V, WSL, VirtualBox, VPN bağdaştırıcıları: tablet bunlardan erişemez.</summary>
    private static bool IsVirtual(NetworkInterface n) =>
        Regex.IsMatch(n.Description + " " + n.Name, "Hyper-V|vEthernet|VirtualBox|VMware|WSL|TAP-|WireGuard|Tailscale|ZeroTier", RegexOptions.IgnoreCase);
}
