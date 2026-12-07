using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace DeckOS.Shortcuts;

/// <summary>
/// Discord'un kendi "Sustur" ve "Sağırlaştır" düğmelerine Windows UI Automation (erişilebilirlik) ile basar
/// ve durumlarını okur. Discord öne gelmeden çalışır: simge durumunda ya da tepsideyken de.
/// Kurulum, Discord geliştirici kaydı ya da kısayol ataması gerekmez.
/// Not: düğmeye basmak klavye odağını bir anlığına Discord'a verir; önceki pencere hemen geri getirilir.
/// </summary>
internal sealed class DiscordUi
{
    private const int ButtonControlType = 50000;
    private const int ControlTypeProperty = 30003;
    private const int NameProperty = 30005;
    private const int ClassNameProperty = 30012;
    private const int TogglePatternId = 10015;
    private const int TreeScopeDescendants = 4;

    private static readonly string[] ProcessNames = ["Discord", "DiscordPTB", "DiscordCanary"];
    private static readonly string[] MuteNames = ["Mute", "Sustur", "Unmute", "Susturmayı Kaldır"];
    private static readonly string[] DeafenNames = ["Deafen", "Sağırlaştır", "Undeafen", "Sağırlaştırmayı Kaldır"];

    private readonly Lock _lock = new();
    private IUIAutomation? _uia;
    private IUIAutomationCondition? _buttons;

    public sealed record State(bool Muted, bool Deafened);

    /// <summary>Discord açık değilse ya da düğmeler bulunamazsa null.</summary>
    public State? Read()
    {
        lock (_lock)
        {
            var found = Find();
            return found is null ? null : new State(IsOn(found.Value.Mute), IsOn(found.Value.Deafen));
        }
    }

    /// <summary>Düğmeye basar, gerçek yeni durumu döndürür. Discord bulunamazsa null.</summary>
    public State? Press(bool deafen)
    {
        lock (_lock)
        {
            var found = Find();
            if (found is null)
            {
                return null;
            }

            var button = deafen ? found.Value.Deafen : found.Value.Mute;
            var before = IsOn(button);
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var foreground = GetForegroundWindow();
                button.Toggle();
                RestoreForeground(foreground);

                // Simge durumuna yeni alınmış pencerede ilk basış nadiren kaybolur: değişmediyse bir kez daha bas.
                var deadline = Environment.TickCount64 + 400;
                while (Environment.TickCount64 < deadline && IsOn(button) == before)
                {
                    Thread.Sleep(40);
                }

                if (IsOn(button) != before)
                {
                    break;
                }
            }

            // Sağırlığı kaldırmak sessizi de değiştirebilir: ikisini birden oku.
            return new State(IsOn(found.Value.Mute), IsOn(found.Value.Deafen));
        }
    }

    private (IUIAutomationTogglePattern Mute, IUIAutomationTogglePattern Deafen)? Find()
    {
        var window = FindWindow();
        if (window == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            _uia ??= (IUIAutomation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("ff48dba4-60ef-4201-aa87-54103eef594e"))!)!;
            _buttons ??= _uia.CreatePropertyCondition(ControlTypeProperty, ButtonControlType);

            // Chromium erişilebilirlik ağacını ilk sorguda açar: ilk denemede boş gelebilir.
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var root = _uia.ElementFromHandle(window);
                var all = root.FindAll(TreeScopeDescendants, _buttons);
                IUIAutomationTogglePattern? mute = null, deafen = null;
                var audio = new List<IUIAutomationElement>();
                for (var i = 0; i < all.Length; i++)
                {
                    var element = all.GetElement(i);
                    if ((element.GetCurrentPropertyValue(ClassNameProperty) as string)?.Contains("audioButtonWithMenu", StringComparison.Ordinal) == true)
                    {
                        audio.Add(element);
                        continue;
                    }

                    var name = element.GetCurrentPropertyValue(NameProperty) as string;
                    if (mute is null && MuteNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        mute = Toggle(element);
                    }
                    else if (deafen is null && DeafenNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        deafen = Toggle(element);
                    }
                }

                // Sınıf adına göre (dilden bağımsız): sol alttaki ilk düğme sustur, ikincisi sağırlaştır.
                if (audio.Count >= 2)
                {
                    mute = Toggle(audio[0]) ?? mute;
                    deafen = Toggle(audio[1]) ?? deafen;
                }

                if (mute is not null && deafen is not null)
                {
                    return (mute, deafen);
                }

                Thread.Sleep(300);
            }
        }
        catch (COMException)
        {
            // Discord kapanırken ya da arayüz yeniden çizilirken: sonraki denemede tekrar bulunur.
        }
        catch (InvalidCastException)
        {
        }

        return null;
    }

    private static IUIAutomationTogglePattern? Toggle(IUIAutomationElement element) =>
        element.GetCurrentPattern(TogglePatternId) as IUIAutomationTogglePattern;

    private static bool IsOn(IUIAutomationTogglePattern toggle) => toggle.CurrentToggleState() == 1;

    /// <summary>Discord'un ana penceresi (gizli olsa da: tepsiye küçültülmüşken görünmez).</summary>
    private static IntPtr FindWindow()
    {
        var pids = new HashSet<int>();
        foreach (var name in ProcessNames)
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                pids.Add(process.Id);
                process.Dispose();
            }
        }

        if (pids.Count == 0)
        {
            return IntPtr.Zero;
        }

        var best = IntPtr.Zero;
        var className = new StringBuilder(64);
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (!pids.Contains((int)pid))
            {
                return true;
            }

            className.Clear();
            GetClassName(hwnd, className, className.Capacity);
            if (className.ToString() != "Chrome_WidgetWin_1" || GetWindowTextLength(hwnd) == 0)
            {
                return true;
            }

            var title = new StringBuilder(GetWindowTextLength(hwnd) + 1);
            GetWindowText(hwnd, title, title.Capacity);
            if (title.ToString().EndsWith("Discord", StringComparison.Ordinal))
            {
                best = hwnd;
                return false;
            }

            if (best == IntPtr.Zero)
            {
                best = hwnd;
            }

            return true;
        }, IntPtr.Zero);
        return best;
    }

    /// <summary>Basış Discord'a odak verdiyse önceki pencereyi (oyun, tarayıcı) geri getir.</summary>
    private static void RestoreForeground(IntPtr previous)
    {
        var now = GetForegroundWindow();
        if (previous == IntPtr.Zero || now == previous)
        {
            return;
        }

        var nowThread = GetWindowThreadProcessId(now, out _);
        var me = GetCurrentThreadId();
        var attached = nowThread != 0 && nowThread != me && AttachThreadInput(me, nowThread, true);
        try
        {
            BringWindowToTop(previous);
            SetForegroundWindow(previous);
        }
        finally
        {
            if (attached)
            {
                AttachThreadInput(me, nowThread, false);
            }
        }
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint attach, uint attachTo, bool value);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    // ---- UIAutomationClient.h arayüzlerinin kullanılan kısmı. Sıra vtable sırasıdır: kullanılmayanlar yer tutucu.

    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        void CompareElements();
        void CompareRuntimeIds();
        void GetRootElement();
        IUIAutomationElement ElementFromHandle(IntPtr hwnd);
        void ElementFromPoint();
        void GetFocusedElement();
        void GetRootElementBuildCache();
        void ElementFromHandleBuildCache();
        void ElementFromPointBuildCache();
        void GetFocusedElementBuildCache();
        void CreateTreeWalker();
        void ControlViewWalker();
        void ContentViewWalker();
        void RawViewWalker();
        void RawViewCondition();
        void ControlViewCondition();
        void ContentViewCondition();
        void CreateCacheRequest();
        void CreateTrueCondition();
        void CreateFalseCondition();
        IUIAutomationCondition CreatePropertyCondition(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value);
    }

    [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationCondition
    {
    }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        void SetFocus();
        void GetRuntimeId();
        void FindFirst();
        IUIAutomationElementArray FindAll(int scope, IUIAutomationCondition condition);
        void FindFirstBuildCache();
        void FindAllBuildCache();
        void BuildUpdatedCache();

        [return: MarshalAs(UnmanagedType.Struct)]
        object GetCurrentPropertyValue(int propertyId);

        void GetCurrentPropertyValueEx();
        void GetCachedPropertyValue();
        void GetCachedPropertyValueEx();
        void GetCurrentPatternAs();
        void GetCachedPatternAs();

        [return: MarshalAs(UnmanagedType.IUnknown)]
        object GetCurrentPattern(int patternId);
    }

    [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElementArray
    {
        int Length { get; }

        IUIAutomationElement GetElement(int index);
    }

    [ComImport, Guid("94cf8058-9b8d-4ab9-8bfd-4cd0a33c8c70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationTogglePattern
    {
        void Toggle();

        int CurrentToggleState();
    }
}
