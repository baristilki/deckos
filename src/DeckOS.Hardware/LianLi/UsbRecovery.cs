using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DeckOS.Hardware.LianLi;

/// <summary>
/// Takılı kalmış USB aygıtını yeniden başlatır. Görülen durum: bilgisayar açılışında Lian Li kablosuz alıcısı
/// kasanın USB hub'ında tanınamıyor; Windows onu "Bilinmeyen USB Aygıtı (Bağlantı Noktası Sıfırlanamadı)",
/// USB\VID_0000&amp;PID_0001 olarak gösteriyor ve alıcı hiç görünmüyor. Aygıtı yeniden başlatmak (Aygıt Yöneticisi'nde
/// devre dışı/etkin ya da pnputil /restart-device) alıcıyı geri getiriyor (denendi). DeckOS yönetici olarak çalışır.
/// </summary>
internal static class UsbRecovery
{
    private const string FailedPrefix = @"USB\VID_0000&PID_0001\";

    /// <summary>Şu an bağlı, sorunlu (problem kodu olan) ve kimliği tanınamamış USB aygıtları.</summary>
    public static List<string> FailedUnknownDevices()
    {
        var result = new List<string>();
        const uint filter = 0x1 /* ENUMERATOR */ | 0x100 /* PRESENT */;
        if (CM_Get_Device_ID_List_Size(out var size, "USB", filter) != 0 || size == 0)
        {
            return result;
        }

        var buffer = new char[size];
        if (CM_Get_Device_ID_List("USB", buffer, size, filter) != 0)
        {
            return result;
        }

        foreach (var id in new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!id.StartsWith(FailedPrefix, StringComparison.OrdinalIgnoreCase)
                || CM_Locate_DevNode(out var node, id, 0) != 0
                || CM_Get_DevNode_Status(out _, out var problem, node, 0) != 0
                || problem == 0)
            {
                continue;
            }

            result.Add(id);
        }

        return result;
    }

    /// <summary>Aygıtı yeniden başlatır (pnputil). Başarılıysa true.</summary>
    public static bool Restart(string instanceId)
    {
        var info = new ProcessStartInfo("pnputil.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        info.ArgumentList.Add("/restart-device");
        info.ArgumentList.Add(instanceId);
        using var process = Process.Start(info);
        if (process is null)
        {
            return false;
        }

        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        if (!process.WaitForExit(20000))
        {
            try { process.Kill(); } catch (InvalidOperationException) { }
            return false;
        }

        return process.ExitCode == 0;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List_Size(out uint length, string filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List(string filter, [Out] char[] buffer, uint length, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNode(out uint devInst, string deviceId, uint flags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);
}
