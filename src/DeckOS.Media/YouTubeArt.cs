using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace DeckOS.Media;

/// <summary>
/// Tarayıcıda YouTube çalarken Windows'a verilen kapak çok küçük (Chrome ~150×83 px gönderiyor, iPad'de bulanık).
/// Videoyu çalan tarayıcı penceresini başlığından bulur, adres çubuğundaki adresten video kimliğini okur
/// (UI Automation) ve YouTube'un büyük kapağını (i.ytimg.com) indirir. Sonuç başlığa göre önbellekte tutulur;
/// bulunamazsa Windows'un küçük kapağı kullanılmaya devam eder.
/// </summary>
internal sealed partial class YouTubeArt(ILogger logger)
{
    private const int EditControlType = 50004;
    private const int ControlTypeProperty = 30003;
    private const int ValueProperty = 30045;
    private const int TreeScopeDescendants = 4;
    private const int MaxCache = 24;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private static readonly string[] Sizes = ["maxresdefault.jpg", "hq720.jpg", "sddefault.jpg", "mqdefault.jpg"];

    private readonly Lock _lock = new();
    private readonly Dictionary<string, byte[]?> _cache = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();
    private readonly HashSet<string> _pending = new(StringComparer.Ordinal);

    /// <summary>Chromium tabanlı tarayıcı mı (Chrome, Edge, Brave, Opera, Vivaldi).</summary>
    public static bool IsBrowser(string? appId) => appId is not null
        && (appId.Contains("chrome", StringComparison.OrdinalIgnoreCase) || appId.Contains("msedge", StringComparison.OrdinalIgnoreCase)
            || appId.Contains("brave", StringComparison.OrdinalIgnoreCase) || appId.Contains("opera", StringComparison.OrdinalIgnoreCase)
            || appId.Contains("vivaldi", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Önbellekte varsa büyük kapak; yoksa null döner ve arka planda aramaya başlar (bitince <paramref name="found"/> çağrılır).
    /// </summary>
    public byte[]? Get(string title, Action found)
    {
        lock (_lock)
        {
            if (_cache.TryGetValue(title, out var art))
            {
                return art;
            }

            if (!_pending.Add(title))
            {
                return null;
            }
        }

        _ = Task.Run(async () =>
        {
            byte[]? art = null;
            try
            {
                art = await LookupAsync(title);
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "YouTube kapağı alınamadı");
            }

            lock (_lock)
            {
                _pending.Remove(title);
                _cache[title] = art;
                _order.Enqueue(title);
                while (_order.Count > MaxCache)
                {
                    _cache.Remove(_order.Dequeue());
                }
            }

            if (art is not null)
            {
                found();
            }
        });
        return null;
    }

    private async Task<byte[]?> LookupAsync(string title)
    {
        // Chrome erişilebilirlik ağacını ilk istekte kurar: ilk denemede adres çubuğu boş gelebilir.
        string? id = null;
        for (var attempt = 0; attempt < 3 && id is null; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(1200);
            }

            id = FindVideoId(title);
        }

        if (id is null)
        {
            return null;
        }

        foreach (var size in Sizes)
        {
            using var response = await Http.GetAsync($"https://i.ytimg.com/vi/{id}/{size}");
            if (!response.IsSuccessStatusCode)
            {
                continue;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync();
            if (bytes.Length > 2000)
            {
                logger.LogDebug("YouTube kapağı: {Id} {Size}", id, size);
                return bytes;
            }
        }

        return null;
    }

    /// <summary>Başlığında medya adı geçen tarayıcı penceresinin adres çubuğundaki YouTube video kimliği.</summary>
    private string? FindVideoId(string title)
    {
        var windows = new List<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd))
            {
                return true;
            }

            var cls = new StringBuilder(64);
            GetClassName(hwnd, cls, cls.Capacity);
            if (cls.ToString() != "Chrome_WidgetWin_1")
            {
                return true;
            }

            var length = GetWindowTextLength(hwnd);
            if (length <= 0)
            {
                return true;
            }

            var text = new StringBuilder(length + 1);
            GetWindowText(hwnd, text, text.Capacity);
            if (text.ToString().Contains(title, StringComparison.CurrentCultureIgnoreCase))
            {
                windows.Add(hwnd);
            }

            return true;
        }, IntPtr.Zero);

        if (windows.Count == 0)
        {
            return null;
        }

        var uia = (IUIAutomation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("ff48dba4-60ef-4201-aa87-54103eef594e"))!)!;
        try
        {
            var edits = uia.CreatePropertyCondition(ControlTypeProperty, EditControlType);
            foreach (var window in windows)
            {
                try
                {
                    var edit = uia.ElementFromHandle(window).FindFirst(TreeScopeDescendants, edits);
                    if (edit?.GetCurrentPropertyValue(ValueProperty) is string url && VideoId().Match(url) is { Success: true } m)
                    {
                        return m.Groups[1].Value;
                    }
                }
                catch (COMException)
                {
                    // Pencere kapanmış ya da erişilebilirlik henüz hazır değil.
                }
            }
        }
        finally
        {
            Marshal.FinalReleaseComObject(uia);
        }

        return null;
    }

    [GeneratedRegex(@"(?:youtube\.com/(?:watch\?(?:.*&)?v=|shorts/|live/)|youtu\.be/)([A-Za-z0-9_-]{11})")]
    private static partial Regex VideoId();

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hwnd);

    // UIAutomationClient.h: kullanılan yöntemlere kadar vtable sırası (DiscordUi.cs ile aynı yaklaşım).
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
        IUIAutomationElement? FindFirst(int scope, IUIAutomationCondition condition);
        void FindAll();
        void FindFirstBuildCache();
        void FindAllBuildCache();
        void BuildUpdatedCache();

        [return: MarshalAs(UnmanagedType.Struct)]
        object GetCurrentPropertyValue(int propertyId);
    }
}
