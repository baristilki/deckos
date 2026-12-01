using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PcCompanion.Hardware.LianLi;

/// <summary>
/// WinUSB sürücülü bir USB cihazı (Windows'un kendi sürücüsü; ek kurulum gerekmez). Bulk uç noktalarıyla
/// 64 baytlık paket yazar/okur. WinUSB bir cihazı aynı anda tek programa açtırır: L-Connect açıkken açılamaz.
/// </summary>
internal sealed class WinUsbDevice : IDisposable
{
    private const int PacketSize = 64;

    private readonly SafeFileHandle _file;
    private readonly IntPtr _usb;
    private byte _out = 0x01;
    private byte _in = 0x81;

    private WinUsbDevice(SafeFileHandle file, IntPtr usb)
    {
        _file = file;
        _usb = usb;
    }

    /// <summary>Arayüz GUID'i altındaki aygıt yollarından, adında "pid_xxxx" geçeni açar.</summary>
    public static WinUsbDevice Open(Guid interfaceGuid, ushort productId)
    {
        var path = DevicePaths(interfaceGuid)
            .FirstOrDefault(p => p.Contains($"pid_{productId:x4}", StringComparison.OrdinalIgnoreCase))
            ?? throw new IOException($"USB aygıtı bulunamadı (PID {productId:X4})");
        return OpenPath(path);
    }

    /// <summary>Bir arayüz GUID'i altındaki, adında verilen "vid_xxxx" geçen tüm aygıt yolları.</summary>
    public static IReadOnlyList<string> Paths(Guid interfaceGuid, ushort vendorId) =>
        DevicePaths(interfaceGuid).Where(p => p.Contains($"vid_{vendorId:x4}", StringComparison.OrdinalIgnoreCase)).ToList();

    public static WinUsbDevice OpenPath(string path)
    {
        var file = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000080, IntPtr.Zero);
        if (file.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            throw error == 5
                ? new UnauthorizedAccessException("Aygıtı başka bir program kullanıyor (L-Connect açık olabilir)")
                : new Win32Exception(error, "USB aygıtı açılamadı");
        }

        if (!WinUsb_Initialize(file, out var usb))
        {
            var error = Marshal.GetLastWin32Error();
            file.Dispose();
            throw new Win32Exception(error, "WinUSB başlatılamadı");
        }

        var device = new WinUsbDevice(file, usb);
        device.FindPipes();
        return device;
    }

    public void Write(ReadOnlySpan<byte> packet)
    {
        var buffer = packet.ToArray();
        SetTimeout(_out, 1000);
        if (!WinUsb_WritePipe(_usb, _out, buffer, (uint)buffer.Length, out var written, IntPtr.Zero) || written != buffer.Length)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "USB yazma başarısız");
        }
    }

    /// <summary>
    /// Tek paket okur; zaman aşımında boş döner. Tampon uç noktanın paket boyunda olmalı:
    /// daha büyük tamponla WinUSB dolmasını bekler ve zaman aşımında gelen veriyi atar (denendi).
    /// </summary>
    public byte[] ReadPacket(uint timeoutMs, int size = PacketSize)
    {
        SetTimeout(_in, timeoutMs);
        var buffer = new byte[size];
        return WinUsb_ReadPipe(_usb, _in, buffer, (uint)buffer.Length, out var read, IntPtr.Zero)
            ? buffer[..(int)read]
            : [];
    }

    /// <summary>İlk paketi <paramref name="firstMs"/>, sonrakileri <paramref name="nextMs"/> bekleyerek sessizlik gelene kadar okur.</summary>
    public byte[] ReadUntilQuiet(uint firstMs, uint nextMs, int maxBytes)
    {
        var all = new List<byte>(512);
        var part = ReadPacket(firstMs);
        while (part.Length > 0 && all.Count < maxBytes)
        {
            all.AddRange(part);
            part = ReadPacket(nextMs);
        }

        return all.ToArray();
    }

    /// <summary>Bekleyen eski yanıtları atar (önceki zaman aşımından kalan paketler).</summary>
    public void Drain()
    {
        while (ReadPacket(5).Length > 0)
        {
        }
    }

    public void Dispose()
    {
        WinUsb_Free(_usb);
        _file.Dispose();
    }

    private void FindPipes()
    {
        if (!WinUsb_QueryInterfaceSettings(_usb, 0, out var desc))
        {
            return;
        }

        for (byte i = 0; i < desc.bNumEndpoints; i++)
        {
            if (WinUsb_QueryPipe(_usb, 0, i, out var pipe))
            {
                if ((pipe.PipeId & 0x80) != 0) _in = pipe.PipeId;
                else _out = pipe.PipeId;
            }
        }
    }

    private void SetTimeout(byte pipe, uint ms) => WinUsb_SetPipePolicy(_usb, pipe, 3 /* PIPE_TRANSFER_TIMEOUT */, 4, ref ms);

    private static List<string> DevicePaths(Guid guid)
    {
        var list = new List<string>();
        var set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, 0x12 /* PRESENT | DEVICEINTERFACE */);
        if (set == new IntPtr(-1))
        {
            return list;
        }

        try
        {
            var data = new SpDeviceInterfaceData { CbSize = Marshal.SizeOf<SpDeviceInterfaceData>() };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data); i++)
            {
                SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out var size, IntPtr.Zero);
                var buffer = Marshal.AllocHGlobal((int)size);
                try
                {
                    Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6); // SP_DEVICE_INTERFACE_DETAIL_DATA.cbSize
                    if (SetupDiGetDeviceInterfaceDetail(set, ref data, buffer, size, out _, IntPtr.Zero))
                    {
                        list.Add(Marshal.PtrToStringUni(buffer + 4)!);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }

        return list;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public int CbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InterfaceDescriptor
    {
        public byte bLength, bDescriptorType, bInterfaceNumber, bAlternateSetting, bNumEndpoints,
            bInterfaceClass, bInterfaceSubClass, bInterfaceProtocol, iInterface;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PipeInformation
    {
        public int PipeType;
        public byte PipeId;
        public ushort MaximumPacketSize;
        public byte Interval;
    }

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr parent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid guid, uint index, ref SpDeviceInterfaceData data);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SpDeviceInterfaceData data, IntPtr detail, uint size, out uint required, IntPtr info);

    [DllImport("setupapi.dll")]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_Initialize(SafeFileHandle file, out IntPtr usb);

    [DllImport("winusb.dll")]
    private static extern bool WinUsb_Free(IntPtr usb);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_QueryInterfaceSettings(IntPtr usb, byte alternate, out InterfaceDescriptor descriptor);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_QueryPipe(IntPtr usb, byte alternate, byte index, out PipeInformation pipe);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_SetPipePolicy(IntPtr usb, byte pipe, uint policy, uint length, ref uint value);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_WritePipe(IntPtr usb, byte pipe, byte[] buffer, uint length, out uint written, IntPtr overlapped);

    [DllImport("winusb.dll", SetLastError = true)]
    private static extern bool WinUsb_ReadPipe(IntPtr usb, byte pipe, byte[] buffer, uint length, out uint read, IntPtr overlapped);
}
