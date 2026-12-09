using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Drawing;
using System.Windows.Forms;
using DeckOS.Server.Desktop;

namespace DeckOS.Server.Admin;

/// <summary>
/// Buton ayarındaki "Program aç" için: Başlat menüsündeki kurulu programlar, ikonları ve
/// Windows'un kendi "Dosya seç" penceresi. Kullanıcı exe yolunu elle yazmak zorunda kalmasın.
/// Yalnız yönetim sayfasından (bu PC) çağrılır.
/// </summary>
public static class AppPicker
{
    private static readonly string[] Skip = ["uninstall", "kaldır", "readme", "help", "yardım", "license", "lisans", "website", "web site", "documentation"];

    public sealed record AppEntry(string Name, string Path, string Folder);

    /// <summary>Başlat menüsündeki kısayollar (.lnk / .url), ada göre, yinelenenler ve kaldırıcılar hariç.</summary>
    public static List<AppEntry> InstalledApps()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        };
        var seen = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        var list = new List<AppEntry>();
        foreach (var root in roots.Where(Directory.Exists))
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(root, "*.*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                    .Where(f => f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
            catch (IOException)
            {
                continue;
            }

            foreach (var file in files)
            {
                var name = System.IO.Path.GetFileNameWithoutExtension(file);
                if (Skip.Any(s => name.Contains(s, StringComparison.CurrentCultureIgnoreCase)) || !seen.Add(name))
                {
                    continue;
                }

                var folder = System.IO.Path.GetRelativePath(root, System.IO.Path.GetDirectoryName(file)!);
                list.Add(new AppEntry(name, file, folder == "." ? "" : folder));
            }
        }

        return list.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static readonly string[] ProgramExt = [".exe", ".com", ".bat", ".cmd", ".msc", ".appref-ms"];
    // Windows'un yönetim araçları (Olay Görüntüleyicisi, Bilgisayar Yönetimi...): widget'ta kalabalık eder.
    private static readonly string[] ToolFolders = ["Administrative Tools", "Windows Tools", "Yönetimsel Araçlar", "Windows Araçları", "System Tools", "Sistem Araçları"];
    private static readonly string[] NotPrograms = ["manual", "kılavuz", "guide", "release notes", "what's new", "application verifier", "administrative tools"];

    /// <summary>
    /// Programlar widget'ı için: kısayol gerçekten bir program mı (doküman, klasör, kılavuz değil).
    /// .lnk hedefi .exe vb. olmalı; hedefi okunamayan kısayollar (Mağaza uygulamaları) ve .url (Steam oyunları) kalır.
    /// </summary>
    public static bool IsProgram(AppEntry app)
    {
        if (NotPrograms.Any(n => app.Name.Contains(n, StringComparison.CurrentCultureIgnoreCase))
            || ToolFolders.Any(n => app.Folder.Contains(n, StringComparison.CurrentCultureIgnoreCase)))
        {
            return false;
        }

        if (!app.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        try
        {
            var target = ResolveLink(app.Path)?.Target;
            if (string.IsNullOrWhiteSpace(target))
            {
                return true;
            }

            return !Directory.Exists(target)
                   && ProgramExt.Any(e => target.EndsWith(e, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is ExternalException or InvalidCastException or ArgumentException)
        {
            return true;
        }
    }

    /// <summary>Programın ikonu, 64 px PNG. .lnk ise kısayolun gösterdiği ikon (yoksa hedef exe'ninki).</summary>
    public static byte[]? Icon(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && ResolveLink(path) is { } link)
            {
                if (!string.IsNullOrEmpty(link.IconFile) && File.Exists(link.IconFile)
                    && ProcessIcons.ExeIcon(link.IconFile, link.IconIndex) is { } fromIcon)
                {
                    return fromIcon;
                }

                if (!string.IsNullOrEmpty(link.Target) && File.Exists(link.Target))
                {
                    return ProcessIcons.ExeIcon(link.Target);
                }
            }

            // İnternet kısayolu (Steam oyunları): ikon dosyası içindeki IconFile / IconIndex satırında.
            if (path.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
            {
                string? iconFile = null;
                var iconIndex = 0;
                foreach (var line in File.ReadLines(path))
                {
                    if (line.StartsWith("IconFile=", StringComparison.OrdinalIgnoreCase))
                    {
                        iconFile = Environment.ExpandEnvironmentVariables(line[9..].Trim());
                    }
                    else if (line.StartsWith("IconIndex=", StringComparison.OrdinalIgnoreCase))
                    {
                        int.TryParse(line[10..].Trim(), out iconIndex);
                    }
                }

                if (iconFile is not null && File.Exists(iconFile))
                {
                    if (iconFile.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    {
                        return File.ReadAllBytes(iconFile);
                    }

                    if (ProcessIcons.ExeIcon(iconFile, iconIndex) is { } fromUrl)
                    {
                        return fromUrl;
                    }
                }
            }

            return ProcessIcons.ExeIcon(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or ExternalException)
        {
            return null;
        }
    }

    /// <summary>
    /// Windows'un "Aç" penceresi (en üstte). Seçilen dosyanın yolu; vazgeçilirse null.
    /// Pencere ayrı bir STA iş parçacığında açılır; sunucu beklerken diğer istekler çalışmaya devam eder.
    /// </summary>
    public static Task<string?> PickFileAsync()
    {
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var owner = new Form
                {
                    TopMost = true,
                    ShowInTaskbar = false,
                    StartPosition = FormStartPosition.CenterScreen,
                    Size = new Size(1, 1),
                    FormBorderStyle = FormBorderStyle.None,
                    Opacity = 0,
                };
                owner.Show();
                owner.Activate();
                using var dialog = new OpenFileDialog
                {
                    Title = "DeckOS: butonun açacağı programı seç",
                    Filter = "Programlar ve kısayollar|*.exe;*.lnk;*.url;*.bat;*.cmd;*.ps1|Tüm dosyalar|*.*",
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    DereferenceLinks = false,
                };
                done.TrySetResult(dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileName : null);
            }
            catch (Exception ex)
            {
                done.TrySetException(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return done.Task;
    }

    private sealed record LinkInfo(string? Target, string? IconFile, int IconIndex);

    private static LinkInfo? ResolveLink(string path)
    {
        var link = (IShellLinkW)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))!)!;
        try
        {
            ((IPersistFile)link).Load(path, 0);
            var target = new StringBuilder(520);
            link.GetPath(target, target.Capacity, IntPtr.Zero, 0);
            var icon = new StringBuilder(520);
            link.GetIconLocation(icon, icon.Capacity, out var index);
            return new LinkInfo(
                Environment.ExpandEnvironmentVariables(target.ToString()),
                Environment.ExpandEnvironmentVariables(icon.ToString()),
                index);
        }
        catch (COMException)
        {
            return null;
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    // ShObjIdl.h IShellLinkW: kullanılan yöntemlere kadar vtable sırası.
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr findData, uint flags);
        void GetIDList();
        void SetIDList();
        void GetDescription();
        void SetDescription();
        void GetWorkingDirectory();
        void SetWorkingDirectory();
        void GetArguments();
        void SetArguments();
        void GetHotkey();
        void SetHotkey();
        void GetShowCmd();
        void SetShowCmd();
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder iconPath, int max, out int index);
    }
}
