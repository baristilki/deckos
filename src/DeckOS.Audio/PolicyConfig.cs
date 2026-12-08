using System.Runtime.InteropServices;

namespace DeckOS.Audio;

/// <summary>
/// Windows'un varsayılan ses cihazını değiştirir (Ses ayarlarındaki "Varsayılan olarak ayarla" ile aynı).
/// Resmî bir API yok; Windows 7'den beri değişmeyen IPolicyConfig arayüzü kullanılır (EarTrumpet vb. de böyle yapar).
/// </summary>
internal static class PolicyConfig
{
    /// <summary>Cihazı üç rolün (konsol, multimedya, iletişim) hepsinde varsayılan yapar.</summary>
    public static void SetDefault(string deviceId)
    {
        var config = (IPolicyConfig)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9"))!)!;
        try
        {
            for (var role = 0; role < 3; role++)
            {
                Marshal.ThrowExceptionForHR(config.SetDefaultEndpoint(deviceId, role));
            }
        }
        finally
        {
            Marshal.FinalReleaseComObject(config);
        }
    }

    // vtable sırası: SetDefaultEndpoint 11. yöntem (IUnknown'dan sonra).
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        int GetMixFormat();
        int GetDeviceFormat();
        int ResetDeviceFormat();
        int SetDeviceFormat();
        int GetProcessingPeriod();
        int SetProcessingPeriod();
        int GetShareMode();
        int SetShareMode();
        int GetPropertyValue();
        int SetPropertyValue();

        [PreserveSig]
        int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);

        int SetEndpointVisibility();
    }
}
