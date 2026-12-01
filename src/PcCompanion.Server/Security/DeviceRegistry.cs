using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PcCompanion.Server.Security;

/// <summary>
/// Eşleştirilmiş cihazlar: config/devices.json. Token'ın kendisi değil SHA-256 özeti saklanır;
/// dosya ele geçse bile token'lar elde edilemez. Cihazı silmek için kaydı dosyadan kaldırmak yeterli.
/// </summary>
public sealed class DeviceRegistry
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly string _path;
    private readonly ILogger<DeviceRegistry> _logger;
    private readonly Lock _lock = new();
    private List<DeviceRecord> _devices;

    public DeviceRegistry(AppPaths paths, ILogger<DeviceRegistry> logger)
    {
        _path = Path.Combine(paths.ConfigDir, "devices.json");
        _logger = logger;
        _devices = Load();
    }

    /// <summary>Yeni cihaz kaydeder ve istemciye verilecek token'ı döndürür.</summary>
    public string Register(string name, string remote)
    {
        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        lock (_lock)
        {
            _devices.Add(new DeviceRecord(
                Guid.NewGuid().ToString("N")[..12], name, Hash(token), remote,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            Save();
        }

        _logger.LogInformation("Cihaz eşleştirildi: {Name} ({Remote})", name, remote);
        return token;
    }

    /// <summary>Token geçerliyse cihaz adını döndürür ve son görülme zamanını günceller.</summary>
    public string? Authenticate(string token, string remote)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 200)
        {
            return null;
        }

        var hash = Hash(token);
        lock (_lock)
        {
            // Diskte değişiklik olmuş olabilir (kullanıcı cihaz sildi): her doğrulamada taze oku.
            _devices = Load();
            for (var i = 0; i < _devices.Count; i++)
            {
                var device = _devices[i];
                if (CryptographicOperations.FixedTimeEquals(
                        Encoding.ASCII.GetBytes(device.TokenHash), Encoding.ASCII.GetBytes(hash)))
                {
                    _devices[i] = device with { LastSeen = DateTimeOffset.UtcNow, LastRemote = remote };
                    Save();
                    return device.Name;
                }
            }
        }

        return null;
    }

    /// <summary>Ayar ekranı için: token özeti hariç cihaz listesi.</summary>
    public IReadOnlyList<DeviceInfo> List()
    {
        lock (_lock)
        {
            _devices = Load();
            return _devices
                .Select(d => new DeviceInfo(d.Id, d.Name, d.LastRemote, d.CreatedAt, d.LastSeen))
                .ToList();
        }
    }

    /// <summary>Cihazın eşleştirmesini kaldırır; bir sonraki bağlanışında yeniden eşleştirme ister.</summary>
    public bool Remove(string id)
    {
        lock (_lock)
        {
            _devices = Load();
            var removed = _devices.RemoveAll(d => d.Id == id) > 0;
            if (removed)
            {
                Save();
                _logger.LogInformation("Cihaz eşleştirmesi kaldırıldı: {Id}", id);
            }

            return removed;
        }
    }

    private List<DeviceRecord> Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                return JsonSerializer.Deserialize<List<DeviceRecord>>(File.ReadAllText(_path), JsonOptions) ?? [];
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            _logger.LogWarning("devices.json okunamadı: {Message}", ex.Message);
        }

        return [];
    }

    private void Save()
    {
        try
        {
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_devices, JsonOptions));
            File.Move(temp, _path, overwrite: true);
        }
        catch (IOException ex)
        {
            _logger.LogWarning("devices.json yazılamadı: {Message}", ex.Message);
        }
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public sealed record DeviceInfo(
        string Id, string Name, string LastRemote, DateTimeOffset CreatedAt, DateTimeOffset LastSeen);

    private sealed record DeviceRecord(
        string Id,
        string Name,
        string TokenHash,
        string LastRemote,
        DateTimeOffset CreatedAt,
        DateTimeOffset LastSeen);
}
