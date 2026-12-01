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
        byte[] Pwm,
        byte[] EffectIndex,
        byte Status)
    {
        /// <summary>Anakart ışık senkronu açık (0x40): fan anakart ARGB'sini izler, yükleme kabul etmez.</summary>
        public bool MbLightSync => (Status & 0x40) != 0;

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

    /// <summary>
    /// Ana alıcının RGB saati (0,625 ms'lik tik): GetMac yanıtının [7..11] baytları (BE). Fanlar oynattıkları
    /// animasyonun karesini bu saatten hesaplar: kare = (tik × 100 / kare_süresi_yüzdelik) mod kare_sayısı.
    /// Kaynak: lian-li-linux rgb_clock.rs / sync_clock.rs.
    /// </summary>
    public static uint? ParseClock(byte[] response, byte[] masterMac)
    {
        if (response.Length < 11 || response[0] != UsbGetMac || !response.AsSpan(1, 6).SequenceEqual(masterMac))
        {
            return null;
        }

        return (uint)(response[7] << 24 | response[8] << 16 | response[9] << 8 | response[10]);
    }

    public static byte[] GetDevCommand(byte pages)
    {
        var cmd = new byte[64];
        cmd[0] = UsbGetDev;
        cmd[1] = pages;
        return cmd;
    }

    /// <summary>Ayrıştırır ve yanıtın tam olup olmadığını söyler (başlık doğru ve bildirilen sayıda geçerli kayıt).</summary>
    public static (List<Device> Devices, bool Complete) ParseDevicesChecked(byte[] data)
    {
        if (data.Length < 4 || data[0] != UsbGetDev)
        {
            return ([], false);
        }

        var list = ParseDevices(data);
        return (list, list.Count == data[1] && data[1] > 0);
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
                r[24..28].ToArray(), rpm, r[36..40].ToArray(), r[20..24].ToArray(), r[28]));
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

    // ------------------------------------------------------------------ RGB

    private const byte RfSetRgb = 0x20;
    private const int RgbChunk = 220;
    private const int MaxCompressed = 12_288;

    /// <summary>Fan başına LED sayısı (fan tipine göre).</summary>
    public static int LedsPerFan(Device device) => device.FanTypes[0] switch
    {
        27 or (>= 28 and <= 35) or (>= 51 and <= 58) => 26, // TL (LCD/LED), TL V3
        >= 20 and <= 26 => 40,                              // SL V3 (LED/LCD)
        >= 36 and <= 50 => 44,                              // SL-INF
        >= 59 and <= 62 => 52,                              // SL V4
        _ => 20,
    };

    /// <summary>
    /// Bir RGB animasyonunu (kareler × LED × RGB) fanın döngüde oynatacağı yükleme çerçevelerine çevirir.
    /// Fan animasyonu kendi döndürür; bir kez gönderilir. Efekt kimliği içerik özetidir (FNV-1a, ilk bayt 0x80'li):
    /// GetDev kaydındaki efekt baytlarıyla karşılaştırıp fan sıfırlandıysa yeniden yükleriz.
    /// Kaynak: lian-li-linux wireless/rgb.rs (WirelessRgbUpload).
    /// </summary>
    public static (List<byte[]> Packets, byte[] EffectIndex) RgbUpload(Device device, byte[] masterMac, IReadOnlyList<byte[]> frames, uint intervalHundredths)
    {
        var ledCount = frames[0].Length / 3;
        var raw = new byte[frames.Count * frames[0].Length];
        for (var f = 0; f < frames.Count; f++)
        {
            frames[f].CopyTo(raw, f * frames[0].Length);
        }

        var compressed = TinyUz.Compress(raw);
        if (compressed.Length > MaxCompressed)
        {
            throw new InvalidOperationException($"RGB animasyonu çok büyük ({compressed.Length} bayt)");
        }

        // Kare süresi: 0,625 ms'lik RF tikinin yüzde biri cinsinden (ms × 160). Kesirli olabilir: animasyonun toplam
        // süresi tam istenen döngü süresine oturur, fanlar ortak saatle senkron kalır.
        var hundredths = Math.Clamp(intervalHundredths, 100u, 6_553_599u);
        var ticks = (ushort)(hundredths / 100);
        var fraction = (byte)(hundredths % 100);
        var frameCount = (ushort)frames.Count;

        var hash = 0x811c9dc5u;
        void Mix(byte b) => hash = (hash ^ b) * 0x01000193;
        foreach (var b in compressed) Mix(b);
        Mix((byte)(ticks >> 8)); Mix((byte)ticks); Mix(fraction);
        Mix((byte)(frameCount >> 8)); Mix((byte)frameCount); Mix((byte)ledCount);
        Mix(0); Mix(0); Mix(0); Mix(0); Mix(0); // ikincil bölge yok
        var effect = new[] { (byte)(hash >> 24 | 0x80), (byte)(hash >> 16), (byte)(hash >> 8), (byte)hash };

        var dataPackets = (compressed.Length + RgbChunk - 1) / RgbChunk;
        var packets = new List<byte[]>(dataPackets + 1);
        for (var index = 0; index <= dataPackets; index++)
        {
            var p = new byte[RfSize];
            p[0] = RfSelect;
            p[1] = RfSetRgb;
            device.Mac.CopyTo(p, 2);
            masterMac.CopyTo(p, 8);
            effect.CopyTo(p, 14);
            p[18] = (byte)index;
            p[19] = (byte)(dataPackets + 1);
            if (index == 0)
            {
                p[20] = (byte)(compressed.Length >> 24);
                p[21] = (byte)(compressed.Length >> 16);
                p[22] = (byte)(compressed.Length >> 8);
                p[23] = (byte)compressed.Length;
                p[25] = (byte)(frameCount >> 8);
                p[26] = (byte)frameCount;
                p[27] = (byte)ledCount;
                p[32] = (byte)(ticks >> 8);
                p[33] = (byte)ticks;
                p[34] = fraction;
            }
            else
            {
                var offset = (index - 1) * RgbChunk;
                compressed.AsSpan(offset, Math.Min(RgbChunk, compressed.Length - offset)).CopyTo(p.AsSpan(20));
            }

            packets.Add(p);
        }

        return (packets, effect);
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
