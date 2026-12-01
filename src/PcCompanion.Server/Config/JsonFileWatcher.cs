using System.Text.Json;

namespace PcCompanion.Server.Config;

/// <summary>
/// config klasöründeki bir JSON dosyasını okur ve her kaydedildiğinde yeniden okur.
/// Dosya yoksa varsayılan kopyası (ör. layout.default.json) ile oluşturur.
/// JSON içinde // yorum ve sondaki virgül kabul edilir. Bozuk kayıtta <c>onLoaded</c> çağrılmaz;
/// tüketici son geçerli değeri korur.
/// </summary>
public sealed class JsonFileWatcher : IDisposable
{
    public static readonly JsonDocumentOptions ParseOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private readonly string _directory;
    private readonly string _fileName;
    private readonly string? _defaultFileName;
    private readonly ILogger _logger;
    private readonly Action<JsonElement> _onLoaded;
    private readonly Action? _onMissing;
    private readonly Lock _reloadLock = new();
    private FileSystemWatcher? _watcher;
    private Timer? _debounce;

    public JsonFileWatcher(
        string directory,
        string fileName,
        string? defaultFileName,
        ILogger logger,
        Action<JsonElement> onLoaded,
        Action? onMissing = null)
    {
        _directory = directory;
        _fileName = fileName;
        _defaultFileName = defaultFileName;
        _logger = logger;
        _onLoaded = onLoaded;
        _onMissing = onMissing;
    }

    public string FilePath => Path.Combine(_directory, _fileName);

    /// <summary>Dosyayı hazırlar, bir kez senkron okur ve değişiklikleri izlemeye başlar.</summary>
    public void Start()
    {
        EnsureFromDefault();
        Reload();

        _debounce = new Timer(_ => Reload());
        _watcher = new FileSystemWatcher(_directory, _fileName)
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
        };

        // Editörler kaydederken birden fazla olay üretir (yaz, yeniden adlandır...); 300 ms bekleyip bir kez oku.
        _watcher.Changed += (_, _) => ScheduleReload();
        _watcher.Created += (_, _) => ScheduleReload();
        _watcher.Renamed += (_, _) => ScheduleReload();
        _watcher.EnableRaisingEvents = true;

        _logger.LogInformation("İzleniyor: {Path}", FilePath);
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _debounce?.Dispose();
    }

    private void ScheduleReload() =>
        _debounce?.Change(TimeSpan.FromMilliseconds(300), Timeout.InfiniteTimeSpan);

    private void EnsureFromDefault()
    {
        if (File.Exists(FilePath) || _defaultFileName is null)
        {
            return;
        }

        var defaultPath = Path.Combine(_directory, _defaultFileName);
        if (File.Exists(defaultPath))
        {
            File.Copy(defaultPath, FilePath);
            _logger.LogInformation("Varsayılan kopyalandı: {Path}", FilePath);
        }
        else
        {
            _logger.LogWarning("{Default} bulunamadı", defaultPath);
        }
    }

    private void Reload()
    {
        lock (_reloadLock)
        {
            if (!File.Exists(FilePath))
            {
                _onMissing?.Invoke();
                return;
            }

            if (ReadWithRetry() is not { } text)
            {
                return;
            }

            try
            {
                using var document = JsonDocument.Parse(text, ParseOptions);
                // Clone: document dispose edildikten sonra da yaşar.
                _onLoaded(document.RootElement.Clone());
            }
            catch (JsonException ex)
            {
                _logger.LogWarning("{File} JSON hatası (satır {Line}), önceki değer korunuyor: {Message}",
                    _fileName, ex.LineNumber + 1, ex.Message);
            }
        }
    }

    /// <summary>Kayıt sırasında dosya kısa süre kilitli olabilir.</summary>
    private string? ReadWithRetry()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return File.ReadAllText(FilePath);
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(100 * attempt);
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "{File} okunamadı", _fileName);
                return null;
            }
        }
    }
}
