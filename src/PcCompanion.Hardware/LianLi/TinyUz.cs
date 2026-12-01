namespace PcCompanion.Hardware.LianLi;

/// <summary>
/// tinyuz (sisong/tinyuz, MIT) uyumlu sıkıştırıcı. Lian Li kablosuz fanların yazılımı RGB animasyonlarını bu
/// biçimde açar. Biçim (tuz_dec.c / tuz_enc_code.cpp):
///  - Başta 4 bayt (little-endian) sözlük boyutu = kullanılan en uzak geri mesafe.
///  - "Tip bitleri" ayrı baytlarda, düşük bitten yukarı; bir bit gerektiğinde ve boş yer yoksa akışın o anki
///    sonuna yeni bir tip baytı eklenir (çözücü de tam o noktada okur).
///  - Bit 1 = değişmez bayt (hemen ardından ham bayt). Bit 0 = sözlükten kopya: uzunluk (len-2) 1 veri bitli
///    "xx?" sayısı; önceki kod değişmezse "aynı mesafe" biti; mesafe: 1 bayt (&lt;128) ya da 7 bit + 2 veri bitli sayı.
///    Mesafe kBigPosForLen'den büyükse uzunluk bir eksik yazılır (en az 3).
///  - Kontrol kodu: kopya kodu + mesafe 0; uzunluk 3 = akış sonu.
/// Basit açgözlü LZ77: RGB karelerinde (tek renk, kayan desen) çok iyi sıkışır.
/// </summary>
internal static class TinyUz
{
    private const int MinMatch = 2;
    private const int BigPosForLen = (1 << 11) + (1 << 9) + (1 << 7) - 1;
    private const int MaxDict = 4096;
    private const int MaxMatch = 4096;

    public static byte[] Compress(ReadOnlySpan<byte> input)
    {
        if (input.Length == 0)
        {
            throw new ArgumentException("Boş veri sıkıştırılamaz", nameof(input));
        }

        var w = new Writer();
        w.Code.AddRange(new byte[4]); // sözlük boyutu sonra yazılır

        var i = 0;
        while (i < input.Length)
        {
            var (length, distance) = FindMatch(input, i);
            // 2 baytlık eşleşme kazanç sağlamaz; uzak mesafede (> BigPosForLen) en az 3 zaten şart.
            if (length >= MinMatch + 1)
            {
                w.Match(length, distance);
                i += length;
            }
            else
            {
                w.Literal(input[i]);
                i++;
            }
        }

        w.StreamEnd();
        var dict = Math.Max(1, w.MaxDistance);
        w.Code[0] = (byte)dict;
        w.Code[1] = (byte)(dict >> 8);
        w.Code[2] = (byte)(dict >> 16);
        w.Code[3] = (byte)(dict >> 24);
        return w.Code.ToArray();
    }

    private static (int Length, int Distance) FindMatch(ReadOnlySpan<byte> data, int pos)
    {
        var bestLength = 0;
        var bestDistance = 0;
        var window = Math.Min(pos, MaxDict);
        var limit = Math.Min(MaxMatch, data.Length - pos);
        for (var distance = 1; distance <= window; distance++)
        {
            var start = pos - distance;
            if (data[start] != data[pos])
            {
                continue;
            }

            var length = 1;
            while (length < limit && data[start + length] == data[pos + length])
            {
                length++; // kendi üstüne binen kopya geçerli (çözücü bayt bayt kopyalar)
            }

            if (length > bestLength)
            {
                bestLength = length;
                bestDistance = distance;
                if (length == limit)
                {
                    break;
                }
            }
        }

        return (bestLength, bestDistance);
    }

    private sealed class Writer
    {
        public readonly List<byte> Code = new(1024);
        private int _typesIndex;
        private int _typeCount;
        private bool _haveDataBack;
        private int _distanceBack = 1;

        public int MaxDistance { get; private set; }

        public void Literal(byte value)
        {
            OutType(1);
            Code.Add(value);
            _haveDataBack = true;
        }

        public void Match(int length, int distance)
        {
            OutType(0);
            var sameAsBack = _haveDataBack && distance == _distanceBack;
            var len = length - MinMatch;
            if (!sameAsBack && distance > BigPosForLen)
            {
                len--;
            }

            OutLen(len, 1);
            if (_haveDataBack)
            {
                OutType(sameAsBack ? 1 : 0);
            }

            if (!sameAsBack)
            {
                OutPos(distance);
            }

            MaxDistance = Math.Max(MaxDistance, distance);
            _haveDataBack = false;
            _distanceBack = distance;
        }

        public void StreamEnd()
        {
            OutType(0);
            OutLen(3, 1); // tuz_ctrlType_streamEnd
            if (_haveDataBack)
            {
                OutType(0);
            }

            OutPos(0);
            _typeCount = 0;
        }

        private void OutPos(int pos)
        {
            var big = pos >= 1 << 7;
            if (big)
            {
                pos -= 1 << 7;
            }

            Code.Add((byte)((pos & 0x7F) | (big ? 0x80 : 0)));
            if (big)
            {
                OutLen(pos >> 7, 2);
            }
        }

        /// <summary>"xx?" sayısı: packBit veri biti + devam biti grupları (tuz_enc_code.cpp outLen).</summary>
        private void OutLen(int v, int packBit)
        {
            var count = 1;
            var rest = v;
            while (true)
            {
                var m = 1 << (count * packBit);
                if (rest < m)
                {
                    break;
                }

                rest -= m;
                count++;
            }

            var value = rest;
            while (count-- > 0)
            {
                for (var i = 0; i < packBit; i++)
                {
                    OutType((value >> (count * packBit + i)) & 1);
                }

                OutType(count > 0 ? 1 : 0);
            }
        }

        private void OutType(int bit)
        {
            if (_typeCount == 0)
            {
                _typesIndex = Code.Count;
                Code.Add(0);
            }

            Code[_typesIndex] |= (byte)(bit << _typeCount);
            if (++_typeCount == 8)
            {
                _typeCount = 0;
            }
        }
    }

    /// <summary>Doğrulama için çözücü (tuz_decompress_mem'in birebir karşılığı).</summary>
    public static byte[] Decompress(ReadOnlySpan<byte> code, int maxOutput)
    {
        var output = new List<byte>(maxOutput);
        var p = 4;
        int types = 0, typeCount = 0;
        var distanceBack = 1;
        var haveDataBack = false;

        // C kodundaki _mem_read_lowbits / _def_unpack_len makrolarının aynısı.
        int ReadLowBits(int count, ReadOnlySpan<byte> c, ref int pos)
        {
            var have = typeCount;
            var result = types;
            if (have >= count)
            {
                typeCount = have - count;
                types = result >> count;
                return result;
            }

            int v = c[pos++];
            count -= have;
            typeCount = 8 - count;
            types = v >> count;
            return result | (v << have);
        }

        int UnpackLen(int readBit, ReadOnlySpan<byte> c, ref int pos)
        {
            var v = 0;
            while (true)
            {
                var low = ReadLowBits(readBit, c, ref pos);
                v = (v << (readBit - 1)) + (low & ((1 << (readBit - 1)) - 1));
                if ((low & (1 << (readBit - 1))) == 0)
                {
                    return v;
                }

                v++;
            }
        }

        while (true)
        {
            if ((ReadLowBits(1, code, ref p) & 1) == 0)
            {
                var len = UnpackLen(2, code, ref p);
                int distance;
                if (haveDataBack && (ReadLowBits(1, code, ref p) & 1) != 0)
                {
                    distance = distanceBack;
                }
                else
                {
                    distance = code[p++];
                    if (distance >= 1 << 7)
                    {
                        distance = ((distance & 0x7F) | (UnpackLen(3, code, ref p) << 7)) + (1 << 7);
                    }

                    len += distance > BigPosForLen ? 1 : 0;
                }

                haveDataBack = false;
                if (distance != 0)
                {
                    distanceBack = distance;
                    var start = output.Count - distance;
                    for (var k = 0; k < len + MinMatch; k++)
                    {
                        output.Add(output[start + k]);
                    }
                }
                else if (len == 1)
                {
                    // literalLine: en az 15 ham bayt (bizim sıkıştırıcı üretmez; referans C kodu üretir).
                    var count = UnpackLen(3, code, ref p) + 15;
                    for (var k = 0; k < count; k++)
                    {
                        output.Add(code[p++]);
                    }

                    haveDataBack = true;
                }
                else
                {
                    distanceBack = 1;
                    typeCount = 0;
                    if (len == 3)
                    {
                        return output.ToArray();
                    }

                    if (len != 2)
                    {
                        throw new InvalidDataException("tinyuz: bilinmeyen kontrol kodu " + len);
                    }
                }
            }
            else
            {
                haveDataBack = true;
                output.Add(code[p++]);
                if (output.Count > maxOutput)
                {
                    throw new InvalidDataException("tinyuz: çıktı beklenenden uzun");
                }
            }
        }
    }
}
