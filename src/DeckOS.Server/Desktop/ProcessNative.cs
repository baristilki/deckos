using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DeckOS.Server.Desktop;

/// <summary>İşlem izleyicinin Windows çağrıları. Tek NtQuerySystemInformation çağrısı tüm işlemleri verir (Görev Yöneticisi gibi).</summary>
internal static partial class Native
{
    /// <param name="Created">Başlangıç saati (FILETIME): PID yeniden kullanılınca karışmasın.</param>
    /// <param name="CpuTime">Kullanıcı + çekirdek süresi, 100 ns.</param>
    /// <param name="PrivateWorkingSet">Görev Yöneticisi'nin "Bellek" sütunu, bayt.</param>
    internal readonly record struct ProcessEntry(int Pid, int Parent, int Session, long Created, long CpuTime, long PrivateWorkingSet);

    private const int SystemProcessInformation = 5;
    private const uint StatusInfoLengthMismatch = 0xC0000004;

    // SYSTEM_PROCESS_INFORMATION (x64) alan konumları.
    private const int OffWorkingSetPrivate = 0x08;
    private const int OffCreateTime = 0x20;
    private const int OffUserTime = 0x28;
    private const int OffKernelTime = 0x30;
    private const int OffPid = 0x50;
    private const int OffParent = 0x58;
    private const int OffSession = 0x64;

    private static int _bufferSize = 512 * 1024;

    internal static List<ProcessEntry> ReadProcesses()
    {
        if (IntPtr.Size != 8)
        {
            throw new InvalidOperationException("Yalnız 64 bit Windows destekleniyor.");
        }

        while (true)
        {
            var buffer = Marshal.AllocHGlobal(_bufferSize);
            try
            {
                var status = NtQuerySystemInformation(SystemProcessInformation, buffer, _bufferSize, out var needed);
                if (status == StatusInfoLengthMismatch)
                {
                    _bufferSize = Math.Max(_bufferSize * 2, needed + 64 * 1024);
                    continue;
                }

                if (status != 0)
                {
                    throw new InvalidOperationException($"NtQuerySystemInformation: 0x{status:X8}");
                }

                var list = new List<ProcessEntry>(400);
                var offset = 0;
                while (true)
                {
                    var entry = buffer + offset;
                    list.Add(new ProcessEntry(
                        (int)Marshal.ReadIntPtr(entry, OffPid),
                        (int)Marshal.ReadIntPtr(entry, OffParent),
                        Marshal.ReadInt32(entry, OffSession),
                        Marshal.ReadInt64(entry, OffCreateTime),
                        Marshal.ReadInt64(entry, OffUserTime) + Marshal.ReadInt64(entry, OffKernelTime),
                        Marshal.ReadInt64(entry, OffWorkingSetPrivate)));
                    var next = Marshal.ReadInt32(entry);
                    if (next == 0)
                    {
                        break;
                    }

                    offset += next;
                }

                return list;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    /// <summary>Exe'nin tam yolu; korumalı işlemlerde null.</summary>
    internal static string? ImagePath(int pid)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var buffer = new char[1024];
            var size = buffer.Length;
            return QueryFullProcessImageNameW(handle, 0, buffer, ref size) ? new string(buffer, 0, size) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>Kapatılınca Windows'u çökerten (mavi ekran) işlem mi.</summary>
    internal static bool IsCritical(int pid)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero)
        {
            return true; // açılamıyorsa dokunma
        }

        try
        {
            return !IsProcessCritical(handle, out var critical) || critical;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>Görünür, başlığı olan, gizlenmemiş (cloaked) ana pencereleri olan işlemler.</summary>
    internal static HashSet<int> VisiblewindowPids()
    {
        var pids = new HashSet<int>();
        EnumWindows((hwnd, _) =>
        {
            if (IsWindowVisible(hwnd) && GetWindow(hwnd, GwOwner) == IntPtr.Zero && GetWindowTextLengthW(hwnd) > 0 &&
                (DwmGetWindowAttribute(hwnd, DwmwaCloaked, out var cloaked, sizeof(int)) != 0 || cloaked == 0))
            {
                GetWindowThreadProcessId(hwnd, out var pid);
                pids.Add((int)pid);
                // Mağaza uygulamasının penceresi ApplicationFrameHost'undur; uygulamanın kendisi iç pencerededir.
                EnumChildWindows(hwnd, (child, _) =>
                {
                    GetWindowThreadProcessId(child, out var childPid);
                    if (childPid != pid)
                    {
                        pids.Add((int)childPid);
                    }

                    return true;
                }, IntPtr.Zero);
            }

            return true;
        }, IntPtr.Zero);
        return pids;
    }

    /// <summary>Toplam işlemci: boşta ve meşgul süreler (100 ns).</summary>
    internal static (ulong Idle, ulong Busy) SystemTimes()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
        {
            return (0, 0);
        }

        // Çekirdek süresi boşta süreyi de içerir.
        return (idle, kernel + user - idle);
    }

    internal static (ulong Total, ulong Available) Memory()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status) ? (status.TotalPhys, status.AvailPhys) : (0, 0);
    }

    // ---------------------------------------------------------------- P/Invoke

    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint GwOwner = 4;
    private const int DwmwaCloaked = 14;

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("ntdll.dll")]
    private static extern uint NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, [Out] char[] name, ref int size);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessCritical(IntPtr process, [MarshalAs(UnmanagedType.Bool)] out bool critical);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLengthW(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
}

/// <summary>
/// İşlem başına GPU kullanımı: "GPU Engine" performans sayaçları (Görev Yöneticisi de bunları kullanır).
/// Her motor örneğinin "Running Time" değeri birikimli çalışma süresidir; iki ölçüm arasındaki farkı / geçen süre = kullanım.
/// İşlemin GPU'su = en çok kullandığı motor; toplam = en yüklü motor (tüm işlemler toplamı).
/// Sayaçlar yoksa (eski sürücü) null döner ve widget GPU sütununu gizler.
/// </summary>
internal sealed class GpuSampler
{
    internal sealed record Result(Dictionary<int, double> PerPid, double Total);

    private Dictionary<string, long> _last = new(StringComparer.Ordinal);
    private long _lastTicks;
    private bool _unavailable;

    internal Result? Sample()
    {
        if (_unavailable)
        {
            return null;
        }

        InstanceDataCollection running;
        try
        {
            var data = new PerformanceCounterCategory("GPU Engine").ReadCategory();
            running = data["running time"] ?? throw new InvalidOperationException("Running Time yok");
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _unavailable = true;
            return null;
        }

        var now = Stopwatch.GetTimestamp();
        var elapsed100Ns = _lastTicks == 0 ? 0 : (now - _lastTicks) * 10_000_000.0 / Stopwatch.Frequency;
        var current = new Dictionary<string, long>(running.Count, StringComparer.Ordinal);
        var perPid = new Dictionary<int, double>();
        var perEngine = new Dictionary<string, double>(StringComparer.Ordinal);

        foreach (InstanceData instance in running.Values)
        {
            var name = instance.InstanceName;
            var raw = instance.RawValue;
            current[name] = raw;
            if (elapsed100Ns <= 0 || !_last.TryGetValue(name, out var before) || !TryParse(name, out var pid, out var engine))
            {
                continue;
            }

            var usage = Math.Max(0, raw - before) * 100.0 / elapsed100Ns;
            perPid[pid] = Math.Max(perPid.GetValueOrDefault(pid), usage);
            perEngine[engine] = perEngine.GetValueOrDefault(engine) + usage;
        }

        _last = current;
        _lastTicks = now;
        return elapsed100Ns <= 0 ? new Result([], 0) : new Result(perPid, perEngine.Count > 0 ? perEngine.Values.Max() : 0);
    }

    /// <summary>"pid_1234_luid_0x0_0xD1B5_phys_0_eng_0_engtype_3D" → pid 1234, motor "luid_0x0_0xD1B5_phys_0_eng_0".</summary>
    private static bool TryParse(string name, out int pid, out string engine)
    {
        pid = 0;
        engine = "";
        if (!name.StartsWith("pid_", StringComparison.Ordinal))
        {
            return false;
        }

        var end = name.IndexOf('_', 4);
        if (end < 0 || !int.TryParse(name.AsSpan(4, end - 4), out pid))
        {
            return false;
        }

        var typeAt = name.IndexOf("_engtype_", end, StringComparison.Ordinal);
        engine = typeAt > 0 ? name[(end + 1)..typeAt] : name[(end + 1)..];
        return true;
    }
}
