using System.Net.Sockets;
using System.Text;
using OpenRGB.NET;

namespace DeckOS.Lighting;

/// <summary>
/// OpenRGB'ye efekt (mod) değiştirme paketi (NET_PACKET_ID_RGBCONTROLLER_UPDATEMODE = 1101) gönderir.
///
/// Neden ayrı: OpenRGB.NET 3.1.1'in UpdateMode'u yönü olmayan modlarda (Sabit, Nefes, Kapalı; EVGA ekran kartının
/// neredeyse tüm modları) paketi OpenRGB 1.1'in kabul etmediği biçimde yazıyor — mod sessizce değişmiyordu.
/// Ölçüldü: aynı modlar bu yazıcıyla değişiyor (Kingston Static/Breath, EVGA Breathing/Off/Spectrum Cycle).
/// Paket biçimi OpenRGB RGBController::SetModeDescription ile aynıdır; yönü olmayan modda yön 0 yazılır.
/// Thread-safe değil: RgbService bunu kendi kilidi (_gate) altında çağırır.
/// </summary>
internal sealed class OpenRgbModeWriter(string host, int port) : IDisposable
{
    private const uint PacketRequestProtocol = 40;
    private const uint PacketSetClientName = 50;
    private const uint PacketControllerCount = 0;
    private const uint PacketUpdateMode = 1101;
    private const uint PacketRescanDevices = 140;
    private const uint OurProtocol = 4;

    private TcpClient? _tcp;
    private NetworkStream? _stream;
    private uint _protocol;

    public void UpdateMode(int deviceIndex, Mode mode, Color[]? colors)
    {
        try
        {
            Send(deviceIndex, mode, colors);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            // Bağlantı kopmuş olabilir (OpenRGB yeniden başladı): bir kez yeniden bağlanıp dene.
            Close();
            Send(deviceIndex, mode, colors);
        }
    }

    /// <summary>
    /// OpenRGB'ye cihazları yeniden taratır (NET_PACKET_ID_REQUEST_RESCAN_DEVICES). OpenRGB yalnız açılışta tarar;
    /// G HUB gibi bir program cihazı (ör. Logitech fare) tutarken açıldıysa, program kapatılınca cihaz ancak böyle
    /// görünür. Yanıt yok: tarama arka planda sürer, yeni liste bir sonraki cihaz yenilemesinde gelir.
    /// </summary>
    public void RequestRescan()
    {
        try
        {
            EnsureConnected();
            Write(0, PacketRescanDevices, []);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            Close();
            EnsureConnected();
            Write(0, PacketRescanDevices, []);
        }
    }

    private void Send(int deviceIndex, Mode mode, Color[]? colors)
    {
        EnsureConnected();
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
        {
            w.Write(0u); // data_size, aşağıda doldurulur
            w.Write(mode.Index);
            var name = Encoding.ASCII.GetBytes(mode.Name + "\0");
            w.Write((ushort)name.Length);
            w.Write(name);
            w.Write(mode.Value);
            w.Write((uint)mode.Flags);
            w.Write(mode.SpeedMin);
            w.Write(mode.SpeedMax);
            if (_protocol >= 3)
            {
                w.Write(mode.BrightnessMin);
                w.Write(mode.BrightnessMax);
            }

            w.Write(mode.ColorMin);
            w.Write(mode.ColorMax);
            w.Write(mode.Speed);
            if (_protocol >= 3)
            {
                w.Write(mode.Brightness);
            }

            w.Write(mode.SupportsDirection ? (uint)mode.Direction : 0u);
            w.Write((uint)mode.ColorMode);
            var list = colors ?? (mode.ColorMode == ColorMode.ModeSpecific ? mode.Colors : []);
            w.Write((ushort)list.Length);
            foreach (var c in list)
            {
                w.Write(c.R);
                w.Write(c.G);
                w.Write(c.B);
                w.Write((byte)0);
            }
        }

        var data = ms.ToArray();
        BitConverter.GetBytes((uint)data.Length).CopyTo(data, 0);
        Write((uint)deviceIndex, PacketUpdateMode, data);

        // Gidiş-dönüş: yanıt gelince OpenRGB modu cihaza yazmıştır (sıradaki komutlar ondan sonra gelir).
        Write(0, PacketControllerCount, []);
        Read();
    }

    private void EnsureConnected()
    {
        if (_tcp is { Connected: true } && _stream is not null)
        {
            return;
        }

        Close();
        _tcp = new TcpClient { ReceiveTimeout = 3000, SendTimeout = 3000 };
        _tcp.Connect(host, port);
        _stream = _tcp.GetStream();
        Write(0, PacketRequestProtocol, BitConverter.GetBytes(OurProtocol));
        _protocol = Math.Min(OurProtocol, BitConverter.ToUInt32(Read()));
        Write(0, PacketSetClientName, Encoding.ASCII.GetBytes("DeckOS modes\0"));
    }

    private void Write(uint device, uint packet, byte[] data)
    {
        var header = new byte[16];
        "ORGB"u8.CopyTo(header);
        BitConverter.GetBytes(device).CopyTo(header, 4);
        BitConverter.GetBytes(packet).CopyTo(header, 8);
        BitConverter.GetBytes((uint)data.Length).CopyTo(header, 12);
        _stream!.Write(header);
        _stream.Write(data);
    }

    private byte[] Read()
    {
        var header = new byte[16];
        _stream!.ReadExactly(header);
        var body = new byte[BitConverter.ToUInt32(header, 12)];
        _stream.ReadExactly(body);
        return body;
    }

    private void Close()
    {
        _stream?.Dispose();
        _tcp?.Dispose();
        _stream = null;
        _tcp = null;
    }

    public void Dispose() => Close();
}
