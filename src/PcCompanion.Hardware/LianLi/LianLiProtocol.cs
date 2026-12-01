namespace PcCompanion.Hardware.LianLi;

/// <summary>
/// Lian Li kablosuz fan alıcıları (UNI FAN SL V3 / TL LCD Wireless) protokolü.
/// Kaynak: sgtaziz/lian-li-linux (MIT, tersine mühendislik) — crates/lianli-devices/src/wireless.
///
/// İki USB alıcı vardır:
///  - TX (0416:8040): RF çerçeveleri gönderir (hız, saat senkronu); "GetMac" ile ana alıcı kimliği.
///  - RX (0416:8041): "GetDev" sorgusuyla bağlı fan gruplarını, devirlerini ve PWM'lerini bildirir.
/// RF çerçevesi 240 bayttır ve TX'e 4 × 64 baytlık USB paketiyle gider:
///   [0]=0x10 (SendRF), [1]=parça 0..3, [2]=kanal, [3]=hedef rx (0xFF = yayın), [4..64]=çerçevenin 60 baytı.
/// </summary>
internal static class LianLiProtocol
{
    public static readonly Guid InterfaceGuid = new("1D4B2365-4749-48EA-B38A-7C6FDDDD7E26");
    public const ushort TxProductId = 0x8040;
    public const ushort RxProductId = 0x8041;

    private const byte UsbSendRf = 0x10;
    private const byte UsbGetMac = 0x11;
    private const byte UsbGetDev = 0x10;
    private const byte RfSelect = 0x12;
    private const byte RfPwm = 0x10;
    private const byte RfClockSync = 0x14;
    private const int RfSize = 240;
    private const int RfChunk = 60;
    private const int RecordSize = 42;

    /// <summary>GetDev yanıtındaki bir cihaz kaydı (42 bayt).</summary>
    public sealed record Device(
        byte[] Mac,
        byte[] MasterMac,
        byte Channel,
        byte RxType,
        byte DeviceType,
        int FanCount,
        byte[] FanTypes,
        int[] Rpm,
        byte[] Pwm)
    {
        public string Id => Convert.ToHexString(Mac).ToLowerInvariant();

        /// <summary>Ana alıcının kendi kaydı (0xFF) fan değildir.</summary>
        public bool IsMaster => DeviceType == 0xFF;

        public string Model => FanTypes[0] switch
        {
            >= 20 and <= 22 => "SL V3",
            >= 23 and <= 26 => "SL V3 LCD",
            27 or (>= 32 and <= 35) => "TL LCD",
            >= 28 and <= 31 => "TL",
            >= 36 and <= 39 => "SL-INF",
            >= 43 and <= 50 => "SL-INF V3",
            >= 51 and <= 58 => "TL V3",
            >= 59 and <= 62 => "SL V4",
            _ => "Lian Li",
        };

        /// <summary>Üreticinin fan tipine göre en düşük görev oranı (%). Altında fan durabilir.</summary>
        public int MinDutyPercent => FanTypes[0] switch
        {
            >= 20 and <= 26 or (>= 59 and <= 62) => 14, // SL V3 (LED/LCD), SL V4
            >= 28 and <= 31 or (>= 36 and <= 39) or (>= 51 and <= 58) => 11, // TL, SL-INF, TL V3
            _ => 10,
        };
    }

    public static byte[] GetMacCommand(byte channel)
    {
        var cmd = new byte[64];
        cmd[0] = UsbGetMac;
        cmd[1] = channel;
        return cmd;
    }

    /// <summary>Geçerli ana alıcı yanıtı: [0]=0x11, [1..7] MAC (sıfır değil), [7..11] BE sayaç > 1.</summary>
    public static byte[]? ParseMasterMac(byte[] response)
    {
        if (response.Length < 13 || response[0] != UsbGetMac || response.AsSpan(1, 6).IndexOfAnyExcept((byte)0) < 0)
        {
            return null;
        }

        var counter = (uint)(response[7] << 24 | response[8] << 16 | response[9] << 8 | response[10]);
        return counter > 1 ? response[1..7] : null;
    }

    public static byte[] GetDevCommand(byte pages)
    {
        var cmd = new byte[64];
        cmd[0] = UsbGetDev;
        cmd[1] = pages;
        return cmd;
    }

    public static List<Device> ParseDevices(byte[] data)
    {
        var list = new List<Device>();
        if (data.Length < 4 || data[0] != UsbGetDev)
        {
            return list;
        }

        int count = data[1];
        for (var i = 0; i < count && 4 + (i + 1) * RecordSize <= data.Length; i++)
        {
            var r = data.AsSpan(4 + i * RecordSize, RecordSize);
            if (r[41] != 0x1C)
            {
                continue; // bozuk kayıt
            }

            var rpm = new int[4];
            for (var k = 0; k < 4; k++)
            {
                rpm[k] = (r[28 + 2 * k] & 0x0F) << 8 | r[29 + 2 * k];
            }

            var fanCount = r[19] >= 10 ? r[19] - 10 : r[19]; // ≥10: SL-INF sağdan bağlı
            list.Add(new Device(r[..6].ToArray(), r[6..12].ToArray(), r[12], r[13], r[18], fanCount,
                r[24..28].ToArray(), rpm, r[36..40].ToArray()));
        }

        return list;
    }

    /// <summary>Kanal 1..39 geçerli; değilse ana alıcınınki kullanılır.</summary>
    public static byte TrafficChannel(byte published, byte master) => published is >= 1 and <= 39 ? published : master;

    /// <summary>Hız çerçevesi. slot: bağlı gruplar arasında 1'den başlayan sıra (üreticinin sensör grubu indeksi).</summary>
    public static byte[] PwmFrame(Device device, byte[] masterMac, byte masterChannel, byte slot, byte[] pwm)
    {
        var data = new byte[RfSize];
        data[0] = RfSelect;
        data[1] = RfPwm;
        device.Mac.CopyTo(data, 2);
        masterMac.CopyTo(data, 8);
        data[14] = device.RxType;
        data[15] = masterChannel;
        data[16] = slot;
        pwm.AsSpan(0, 4).CopyTo(data.AsSpan(17));
        return data;
    }

    /// <summary>
    /// Saat senkronu: fanlar saniyede bir bekler; gelmezse donanım varsayılan hızına dönüp ara ara devir sıçratıyor.
    /// [14..64] üreticinin 0x14 "boş" işareti (adres bölgesi; sensör baytı kaçarsa fan alıcıdan düşüyor).
    /// </summary>
    public static byte[] ClockFrame(byte[] masterMac)
    {
        var data = new byte[RfSize];
        data[0] = RfSelect;
        data[1] = RfClockSync;
        masterMac.CopyTo(data, 8);
        data.AsSpan(14, 50).Fill(0x14);
        return data;
    }

    /// <summary>240 baytlık çerçeveyi TX'e 4 paket halinde yazar.</summary>
    public static void SendFrame(WinUsbDevice tx, byte channel, byte rxTarget, byte[] frame)
    {
        var packet = new byte[64];
        for (var chunk = 0; chunk < RfSize / RfChunk; chunk++)
        {
            packet[0] = UsbSendRf;
            packet[1] = (byte)chunk;
            packet[2] = channel;
            packet[3] = rxTarget;
            frame.AsSpan(chunk * RfChunk, RfChunk).CopyTo(packet.AsSpan(4));
            tx.Write(packet);
            Thread.Sleep(1);
        }
    }

    /// <summary>Yüzdeyi 4 yuvalı PWM'e çevirir: fan olmayan yuvalar 0, sıfırdan büyük değerler fan tipinin alt sınırına çekilir.</summary>
    public static byte[] ToPwm(Device device, int percent)
    {
        var minPwm = (byte)(device.MinDutyPercent / 100.0 * 255);
        var value = (byte)Math.Clamp((int)Math.Round(percent * 255 / 100.0), 0, 255);
        if (value > 0 && value < minPwm)
        {
            value = minPwm;
        }

        var pwm = new byte[4];
        for (var i = 0; i < Math.Min(device.FanCount, 4); i++)
        {
            pwm[i] = value;
        }

        return pwm;
    }
}
