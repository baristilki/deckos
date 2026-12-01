using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Extensions.Logging;

namespace PcCompanion.Shortcuts;

/// <summary>
/// Program, dosya, URI (steam://...) ve URL açar. Sunucu yönetici olarak çalışıyorsa açılan şey
/// de yönetici olurdu (oyunlar, Steam, tarayıcı): bunun yerine masaüstü kabuğundan (explorer)
/// normal kullanıcı yetkisiyle açılır. Yöntem: kabuğun IShellDispatch2.ShellExecute'u
/// (Raymond Chen, "How can I launch an unelevated process from my elevated process").
/// </summary>
public sealed class ShellLauncher(ILogger<ShellLauncher> logger)
{
    private static readonly bool Elevated = IsElevated();

    public void Open(string target, string? arguments = null, string? workingDirectory = null)
    {
        if (Elevated)
        {
            try
            {
                ShellExecuteFromDesktop(target, arguments ?? string.Empty, workingDirectory ?? string.Empty);
                return;
            }
            catch (Exception ex)
            {
                // Explorer çalışmıyorsa (ör. oturum açılırken) yönetici olarak aç: hiç açılmamasından iyidir.
                logger.LogWarning("Normal yetkiyle açılamadı, yönetici olarak açılıyor ({Target}): {Message}", target, ex.Message);
            }
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = target,
            Arguments = arguments ?? string.Empty,
            WorkingDirectory = workingDirectory ?? string.Empty,
            UseShellExecute = true,
        })?.Dispose();
    }

    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static void ShellExecuteFromDesktop(string file, string args, string dir)
    {
        var shellWindows = (IShellWindows)Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidShellWindows)!)!;
        try
        {
            object location = CsidlDesktop;
            object empty = new();
            var dispatch = shellWindows.FindWindowSW(ref location, ref empty, SwcDesktop, out _, SwfoNeedDispatch)
                           ?? throw new InvalidOperationException("Masaüstü kabuğu bulunamadı.");

            var serviceProvider = (IServiceProvider)dispatch;
            var sid = SidSTopLevelBrowser;
            var iid = typeof(IShellBrowser).GUID;
            serviceProvider.QueryService(ref sid, ref iid, out var browserObject);
            var browser = (IShellBrowser)browserObject;

            browser.QueryActiveShellView(out var view);
            var iidDispatch = IidIDispatch;
            view.GetItemObject(SvgioBackground, ref iidDispatch, out var folderViewObject);

            // IShellFolderViewDual.Application → IShellDispatch2.ShellExecute (geç bağlama, IDispatch)
            dynamic folderView = folderViewObject;
            dynamic shell = folderView.Application;
            shell.ShellExecute(file, args, dir, string.Empty, 1 /* SW_SHOWNORMAL */);
        }
        finally
        {
            Marshal.FinalReleaseComObject(shellWindows);
        }
    }

    // ------------------------------------------------------------------ COM

    private static readonly Guid ClsidShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    private static readonly Guid SidSTopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid IidIDispatch = new("00020400-0000-0000-C000-000000000046");
    private const int CsidlDesktop = 0;
    private const int SwcDesktop = 8;
    private const int SwfoNeedDispatch = 1;
    private const uint SvgioBackground = 0;

    // Yalnızca kullanılan metotlar doğru imzalı; diğerleri vtable sırasını korumak için yer tutucu.
    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindows
    {
        void _Count();
        void _Item();
        void _NewEnum();
        void _Register();
        void _RegisterPending();
        void _Revoke();
        void _OnNavigate();
        void _OnActivated();

        [return: MarshalAs(UnmanagedType.IDispatch)]
        object FindWindowSW(ref object location, ref object locationRoot, int windowClass, out int hwnd, int options);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        void QueryService(ref Guid service, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object result);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void _GetWindow();
        void _ContextSensitiveHelp();
        void _InsertMenusSB();
        void _SetMenuSB();
        void _RemoveMenusSB();
        void _SetStatusTextSB();
        void _EnableModelessSB();
        void _TranslateAcceleratorSB();
        void _BrowseObject();
        void _GetViewStateStream();
        void _GetControlWindow();
        void _SendControlMsg();
        void QueryActiveShellView(out IShellView view);
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView
    {
        void _GetWindow();
        void _ContextSensitiveHelp();
        void _TranslateAccelerator();
        void _EnableModeless();
        void _UIActivate();
        void _Refresh();
        void _CreateViewWindow();
        void _DestroyViewWindow();
        void _GetCurrentInfo();
        void _AddPropertySheetPages();
        void _SaveViewState();
        void _SelectItem();
        void GetItemObject(uint item, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object result);
    }
}
