using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace PcCompanion.Hardware.LianLi;

/// <summary>
/// Lian Li kablosuz LCD fanlarının ekranları (SL V3 LCD 1CBE:0005, TL LCD 1CBE:0006). Her LCD fan grubu ayrı
/// bir USB aygıtıdır (WinUSB); kablosuz alıcıdan bağımsızdır. Yalnız parlaklık ayarlanır: 0 = ekran kapalı.
///
/// Komut başlıkları 512 bayttır ve DES-CBC ile şifrelenir (anahtar = IV = "slv3tuzx", PKCS7):
///  - eski yol (parlaklık, kare hızı, sürüm): 504 bayt düz metin → 512 bayt.
///  - WinUSB yolu (revizyon sorgusu): 500 bayt → 504 bayt, 512'ye tamamlanır, sonu A1 1A.
/// Düz metin: [0]=komut, [2..4]=1A 6D, [4..8]=zaman damgası (ms, LE), [8..]=parametreler.
/// Kaynak: lian-li-linux (MIT) crypto.rs, slv3_lcd.rs.
/// </summary>
internal sealed class LianLiLcd(ILogger logger)
{
    /// <summary>LCD aygıtlarının WinUSB arayüz GUID'i (MS OS tanımlayıcısıyla gelen genel GUID).</summary>
    private static readonly Guid InterfaceGuid = new("88BAE032-5A81-49F0-BC3D-A4FF138216D6");
    private const ushort VendorId = 0x1CBE;
    private static readonly byte[] Key = "slv3tuzx"u8.ToArray();

    private const byte CmdGetVersion = 0x0A;
    private const byte CmdBrightness = 0x0E;
    private const byte CmdFrameRate = 0x0F;
    private const byte CmdRevision = 0x80;

    private readonly Dictionary<string, int> _applied = new(StringComparer.OrdinalIgnoreCase);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private uint _lastStamp;
    private DateTime _nextScan = DateTime.MinValue;

    /// <summary>Kaç LCD bulundu (ayar ekranı/teşhis için).</summary>
    public int Count { get; private set; }

    /// <summary>
    /// İstenen parlaklığı (0–100; 0 = kapalı) bağlı tüm LCD'lere uygular. Yalnız değişince ya da yeni LCD takılınca
    /// gönderir; aygıt listesi 10 sn'de bir taranır.
    /// </summary>
    public void Apply(int brightness)
    {
        brightness = Math.Clamp(brightness, 0, 100);
        if (DateTime.UtcNow < _nextScan && _applied.Count > 0 && _applied.Values.All(v => v == brightness))
        {
            return;
        }

        _nextScan = DateTime.UtcNow.AddSeconds(10);
        var paths = WinUsbDevice.Paths(InterfaceGuid, VendorId);
        Count = paths.Count;
        foreach (var gone in _applied.Keys.Except(paths, StringComparer.OrdinalIgnoreCase).ToList())
        {
            _applied.Remove(gone);
        }

        foreach (var path in paths)
        {
            if (_applied.TryGetValue(path, out var current) && current == brightness)
            {
                continue;
            }

            try
            {
                using var lcd = WinUsbDevice.OpenPath(path);
                Init(lcd);
                lcd.Write(Legacy(CmdBrightness, [Lut(brightness)]));
                lcd.ReadPacket(1000, 512);
                _applied[path] = brightness;
                logger.LogInformation("Lian Li LCD parlaklığı %{Brightness}{Off}", brightness, brightness == 0 ? " (kapalı)" : "");
            }
            catch (Exception ex)
            {
                logger.LogWarning("Lian Li LCD ayarlanamadı: {Message}", ex.Message);
                _applied.Remove(path);
            }
        }
    }

    /// <summary>Üreticinin açılış sırası: revizyon sorgusu, kare hızı (kablosuz LCD'lerde sabit 120), sürüm.</summary>
    private void Init(WinUsbDevice lcd)
    {
        lcd.Write(WinUsb(CmdRevision, []));
        lcd.ReadPacket(10, 512); // yeni panel yanıt verir, eskisi vermez: ikisi de olur
        lcd.Write(Legacy(CmdFrameRate, [120]));
        lcd.ReadPacket(1000, 512);
        lcd.Write(Legacy(CmdGetVersion, []));
        lcd.ReadPacket(1000, 512);
    }

    /// <summary>Üreticinin parlaklık eğrisi: 0→0, 25→10, 50→30, 75→40, 100→100 (aralar doğrusal).</summary>
    private static byte Lut(int value)
    {
        (int In, int Out)[] points = [(0, 0), (25, 10), (50, 30), (75, 40), (100, 100)];
        value = Math.Clamp(value, 0, 100);
        for (var i = 1; i < points.Length; i++)
        {
            if (value <= points[i].In)
            {
                var (x0, y0) = points[i - 1];
                var (x1, y1) = points[i];
                return (byte)(y0 + (y1 - y0) * (value - x0) / (x1 - x0));
            }
        }

        return 100;
    }

    private byte[] Plain(int size, byte command, byte[] parameters)
    {
        var buffer = new byte[size];
        buffer[0] = command;
        buffer[2] = 0x1A;
        buffer[3] = 0x6D;
        var stamp = (uint)_clock.ElapsedMilliseconds;
        stamp = stamp <= _lastStamp ? _lastStamp + 1 : stamp;
        _lastStamp = stamp;
        BitConverter.GetBytes(stamp).CopyTo(buffer, 4);
        parameters.AsSpan(0, Math.Min(parameters.Length, size - 8)).CopyTo(buffer.AsSpan(8));
        return buffer;
    }

    private static byte[] Encrypt(byte[] plain)
    {
        using var des = DES.Create();
        des.Key = Key;
        return des.EncryptCbc(plain, Key, PaddingMode.PKCS7);
    }

    /// <summary>Eski yol: 504 bayt düz metin → 512 bayt şifreli.</summary>
    private byte[] Legacy(byte command, byte[] parameters) => Encrypt(Plain(504, command, parameters));

    /// <summary>WinUSB yolu: 500 bayt → 504 bayt şifreli + 6 sıfır + A1 1A.</summary>
    private byte[] WinUsb(byte command, byte[] parameters)
    {
        var encrypted = Encrypt(Plain(500, command, parameters));
        var output = new byte[512];
        encrypted.CopyTo(output, 0);
        output[510] = 0xA1;
        output[511] = 0x1A;
        return output;
    }
}
