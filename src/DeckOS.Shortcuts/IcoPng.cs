using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Compression;

namespace DeckOS.Shortcuts;

/// <summary>
/// .ico dosyasındaki en büyük resmi PNG'ye çevirir (iPad'in eski Safari'si .ico'yu arka plan resmi olarak
/// güvenilir göstermiyor). PNG gömülü girişler olduğu gibi döner; 32 bit BMP girişler elle kodlanır.
/// Sonuç dosya yolu + değişme zamanına göre bellekte tutulur.
/// </summary>
public static class IcoPng
{
    private static readonly ConcurrentDictionary<string, (DateTime Stamp, byte[] Png)> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly uint[] CrcTable = BuildCrcTable();

    public static byte[]? FromFile(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var stamp = File.GetLastWriteTimeUtc(path);
            if (Cache.TryGetValue(path, out var hit) && hit.Stamp == stamp)
            {
                return hit.Png;
            }

            var png = Convert(File.ReadAllBytes(path));
            if (png is not null)
            {
                Cache[path] = (stamp, png);
            }

            return png;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static byte[]? Convert(byte[] ico)
    {
        if (ico.Length < 6 || BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(2)) != 1)
        {
            return null;
        }

        int count = BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(4));
        int bestSize = -1, bestOffset = 0, bestLength = 0;
        for (var i = 0; i < count; i++)
        {
            var entry = 6 + 16 * i;
            if (entry + 16 > ico.Length)
            {
                break;
            }

            var size = ico[entry] == 0 ? 256 : ico[entry];
            var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(ico.AsSpan(entry + 8));
            var offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(ico.AsSpan(entry + 12));
            if (offset < 0 || length <= 0 || offset + length > ico.Length || size <= bestSize)
            {
                continue;
            }

            bestSize = size;
            bestOffset = offset;
            bestLength = length;
        }

        if (bestSize < 0)
        {
            return null;
        }

        var data = ico.AsSpan(bestOffset, bestLength);
        if (data.Length > 8 && data[0] == 0x89 && data[1] == (byte)'P' && data[2] == (byte)'N' && data[3] == (byte)'G')
        {
            return data.ToArray();
        }

        return BmpToPng(data);
    }

    /// <summary>ICO içindeki DIB: BITMAPINFOHEADER + alttan üste BGRA satırlar (yükseklik maske dahil 2 katı).</summary>
    private static byte[]? BmpToPng(ReadOnlySpan<byte> dib)
    {
        if (dib.Length < 40)
        {
            return null;
        }

        var header = BinaryPrimitives.ReadInt32LittleEndian(dib);
        var width = BinaryPrimitives.ReadInt32LittleEndian(dib[4..]);
        var height = BinaryPrimitives.ReadInt32LittleEndian(dib[8..]) / 2;
        var bpp = BinaryPrimitives.ReadUInt16LittleEndian(dib[14..]);
        if (bpp != 32 || width <= 0 || height <= 0 || width > 1024 || height > 1024 || header + width * height * 4 > dib.Length)
        {
            return null;
        }

        var pixels = dib[header..];
        var raw = new byte[height * (width * 4 + 1)];
        for (var y = 0; y < height; y++)
        {
            var src = pixels.Slice((height - 1 - y) * width * 4, width * 4);
            var row = y * (width * 4 + 1);
            raw[row] = 0; // filtre yok
            for (var x = 0; x < width; x++)
            {
                raw[row + 1 + x * 4] = src[x * 4 + 2];
                raw[row + 2 + x * 4] = src[x * 4 + 1];
                raw[row + 3 + x * 4] = src[x * 4];
                raw[row + 4 + x * 4] = src[x * 4 + 3];
            }
        }

        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            z.Write(raw);
        }

        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 8; // bit derinliği
        ihdr[9] = 6; // RGBA
        WriteChunk(png, "IHDR", ihdr);
        WriteChunk(png, "IDAT", compressed.ToArray());
        WriteChunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void WriteChunk(Stream output, string type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        output.Write(number);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        output.Write(typeBytes);
        output.Write(data);
        var crc = 0xFFFFFFFFu;
        foreach (var b in typeBytes)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        foreach (var b in data)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        BinaryPrimitives.WriteUInt32BigEndian(number, crc ^ 0xFFFFFFFFu);
        output.Write(number);
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (var n = 0u; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}
