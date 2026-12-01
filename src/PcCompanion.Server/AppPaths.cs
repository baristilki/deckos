namespace PcCompanion.Server;

/// <summary>Web istemcisi, kullanıcı ayarları ve log klasörlerinin çözümlenmiş yolları.</summary>
public sealed class AppPaths(string? webRoot, string configDir, string logDir)
{
    /// <summary>Statik web istemcisi; bulunamazsa null.</summary>
    public string? WebRoot { get; } = webRoot;

    /// <summary>layout.json, settings.json. Her zaman dolu; klasör yoksa oluşturulur.</summary>
    public string ConfigDir { get; } = configDir;

    /// <summary>server.log. Her zaman dolu; klasör yoksa oluşturulur.</summary>
    public string LogDir { get; } = logDir;

    /// <summary>
    /// Geliştirme: depo kökü (web/ ve config/ yan yana) — ayarlar ve loglar depoda.
    /// Kurulu: exe Program Files altında, web/ yanında; ayarlar ve loglar yazılabilir
    /// %ProgramData%\PcCompanion altında (kurulum bu klasöre kullanıcı yazma izni verir).
    /// </summary>
    public static AppPaths Resolve(ServerOptions options)
    {
        var devRoot = FindDevRoot();
        var dataRoot = devRoot
                       ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PcCompanion");

        var web = !string.IsNullOrWhiteSpace(options.WebRoot)
            ? ExistingOrNull(Expand(options.WebRoot))
            : ExistingOrNull(Path.Combine(devRoot ?? AppContext.BaseDirectory, "web"));

        var config = !string.IsNullOrWhiteSpace(options.ConfigDir)
            ? Path.GetFullPath(Expand(options.ConfigDir))
            : Path.Combine(dataRoot, "config");

        var logs = Path.Combine(dataRoot, "logs");

        Directory.CreateDirectory(config);
        Directory.CreateDirectory(logs);
        return new AppPaths(web, config, logs);
    }

    /// <summary>
    /// exe'nin klasöründen yukarı doğru hem "web" hem "config" klasörü olan ilk dizin (geliştirme deposu).
    /// İkisi birden aranır; yalnız "config" aramak kaynak koddaki Config/ klasörüne takılır
    /// (Windows'ta klasör adları büyük/küçük harf duyarsız).
    /// </summary>
    private static string? FindDevRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "web"))
                && Directory.Exists(Path.Combine(dir.FullName, "config")))
            {
                return dir.FullName;
            }
        }

        return null;
    }

    private static string Expand(string path) => Environment.ExpandEnvironmentVariables(path);

    private static string? ExistingOrNull(string path) =>
        Directory.Exists(path) ? Path.GetFullPath(path) : null;
}
