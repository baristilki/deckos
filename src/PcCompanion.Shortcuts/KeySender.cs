using System.ComponentModel;
using System.Runtime.InteropServices;

namespace PcCompanion.Shortcuts;

/// <summary>
/// Klavye girişi (SendInput). Kombinasyon biçimi: "Ctrl+Shift+Esc", "Win+D", "Alt+F4", "F13",
/// "MediaPlayPause", "A", "5". Sanal tuş + tarama kodu birlikte gönderilir: hem uygulamalar hem
/// tarama kodu okuyan oyunlar algılar. Sunucu yönetici olduğu için yönetici pencerelere de ulaşır.
/// </summary>
public static class KeySender
{
    private static readonly Dictionary<string, ushort> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = 0x11, ["control"] = 0x11, ["shift"] = 0x10, ["alt"] = 0x12, ["win"] = 0x5B, ["windows"] = 0x5B,
        ["enter"] = 0x0D, ["return"] = 0x0D, ["esc"] = 0x1B, ["escape"] = 0x1B, ["tab"] = 0x09, ["space"] = 0x20,
        ["backspace"] = 0x08, ["delete"] = 0x2E, ["del"] = 0x2E, ["insert"] = 0x2D, ["ins"] = 0x2D,
        ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pgup"] = 0x21, ["pagedown"] = 0x22, ["pgdn"] = 0x22,
        ["up"] = 0x26, ["down"] = 0x28, ["left"] = 0x25, ["right"] = 0x27,
        ["printscreen"] = 0x2C, ["prtsc"] = 0x2C, ["pause"] = 0x13, ["capslock"] = 0x14, ["numlock"] = 0x90,
        ["scrolllock"] = 0x91, ["apps"] = 0x5D, ["menu"] = 0x5D,
        ["mediaplaypause"] = 0xB3, ["medianext"] = 0xB0, ["mediaprevious"] = 0xB1, ["mediaprev"] = 0xB1,
        ["mediastop"] = 0xB2, ["volumeup"] = 0xAF, ["volumedown"] = 0xAE, ["volumemute"] = 0xAD,
        ["plus"] = 0xBB, ["minus"] = 0xBD, ["comma"] = 0xBC, ["period"] = 0xBE,
        ["numpad0"] = 0x60, ["numpad1"] = 0x61, ["numpad2"] = 0x62, ["numpad3"] = 0x63, ["numpad4"] = 0x64,
        ["numpad5"] = 0x65, ["numpad6"] = 0x66, ["numpad7"] = 0x67, ["numpad8"] = 0x68, ["numpad9"] = 0x69,
    };

    // Genişletilmiş tuşlar: tarama kodunda E0 öneki gerekir (ok tuşları, Insert/Delete, sağ Win...).
    private static readonly HashSet<ushort> Extended =
    [
        0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x2C, 0x5B, 0x5C, 0x5D, 0x6F, 0x90,
        0xAD, 0xAE, 0xAF, 0xB0, 0xB1, 0xB2, 0xB3,
    ];

    /// <summary>Kombinasyonu ayrıştırır; geçersizse açıklayıcı hata fırlatır (ayar dosyası hatalarını erken yakalamak için).</summary>
    public static ushort[] Parse(string combo)
    {
        var parts = combo.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            throw new FormatException("Boş tuş kombinasyonu.");
        }

        var keys = new ushort[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            keys[i] = ToVirtualKey(parts[i]) ?? throw new FormatException($"Bilinmeyen tuş: '{parts[i]}' ({combo})");
        }

        return keys;
    }

    /// <summary>Kombinasyonu basar: tuşlar sırayla basılır, ters sırayla bırakılır.</summary>
    public static void SendCombo(string combo)
    {
        var keys = Parse(combo);
        var inputs = new List<Input>(keys.Length * 2);
        foreach (var vk in keys)
        {
            inputs.Add(Key(vk, up: false));
        }

        for (var i = keys.Length - 1; i >= 0; i--)
        {
            inputs.Add(Key(keys[i], up: true));
        }

        Send(inputs);
    }

    /// <summary>Metni karakter karakter yazar (klavye düzeninden bağımsız, Türkçe karakterler dahil).</summary>
    public static void TypeText(string text)
    {
        var inputs = new List<Input>(text.Length * 2);
        foreach (var ch in text)
        {
            inputs.Add(Unicode(ch, up: false));
            inputs.Add(Unicode(ch, up: true));
        }

        Send(inputs);
    }

    private static ushort? ToVirtualKey(string name)
    {
        if (Named.TryGetValue(name, out var vk))
        {
            return vk;
        }

        if (name.Length == 1)
        {
            var c = char.ToUpperInvariant(name[0]);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                return c;
            }
        }

        // F1–F24
        if (name.Length is 2 or 3 && (name[0] is 'F' or 'f') && int.TryParse(name[1..], out var n) && n is >= 1 and <= 24)
        {
            return (ushort)(0x70 + n - 1);
        }

        return null;
    }

    private static Input Key(ushort vk, bool up)
    {
        var flags = up ? KeyEventFKeyUp : 0u;
        if (Extended.Contains(vk))
        {
            flags |= KeyEventFExtendedKey;
        }

        return new Input
        {
            Type = InputKeyboard,
            Data = new InputUnion
            {
                Keyboard = new KeyboardInput
                {
                    VirtualKey = vk,
                    ScanCode = (ushort)MapVirtualKey(vk, MapVkVkToVsc),
                    Flags = flags,
                },
            },
        };
    }

    private static Input Unicode(char ch, bool up) => new()
    {
        Type = InputKeyboard,
        Data = new InputUnion
        {
            Keyboard = new KeyboardInput
            {
                ScanCode = ch,
                Flags = KeyEventFUnicode | (up ? KeyEventFKeyUp : 0u),
            },
        },
    };

    private static void Send(List<Input> inputs)
    {
        var array = inputs.ToArray();
        var sent = SendInput((uint)array.Length, array, Marshal.SizeOf<Input>());
        if (sent != array.Length)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Tuşlar gönderilemedi (ekran kilitli olabilir).");
        }
    }

    // ------------------------------------------------------------------ Win32

    private const uint InputKeyboard = 1;
    private const uint KeyEventFExtendedKey = 0x0001;
    private const uint KeyEventFKeyUp = 0x0002;
    private const uint KeyEventFUnicode = 0x0004;
    private const uint MapVkVkToVsc = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    // Birleşimin boyutu en büyük üyeye (MOUSEINPUT) göre olmalı, yoksa SendInput boyutu reddeder.
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);
}
