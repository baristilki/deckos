using System.Text.Json;
using System.Text.Json.Nodes;
using PcCompanion.Core.Settings;

namespace PcCompanion.Server.Config;

/// <summary>config/state.json — bkz. <see cref="IStateStore"/>.</summary>
public sealed class StateStore : IStateStore
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly string _path;
    private readonly ILogger<StateStore> _logger;
    private readonly Lock _lock = new();
    private JsonObject _root;

    public StateStore(AppPaths paths, ILogger<StateStore> logger)
    {
        _path = Path.Combine(paths.ConfigDir, "state.json");
        _logger = logger;
        _root = Load();
    }

    public T? Get<T>(string key) where T : class
    {
        lock (_lock)
        {
            try
            {
                return _root[key]?.Deserialize<T>(Options);
            }
            catch (JsonException ex)
            {
                _logger.LogWarning("state.json '{Key}' okunamadı: {Message}", key, ex.Message);
                return null;
            }
        }
    }

    public void Set<T>(string key, T value) where T : class
    {
        lock (_lock)
        {
            _root[key] = JsonSerializer.SerializeToNode(value, Options);
            try
            {
                var temp = _path + ".tmp";
                File.WriteAllText(temp, _root.ToJsonString(Options));
                File.Move(temp, _path, overwrite: true);
            }
            catch (IOException ex)
            {
                _logger.LogWarning("state.json yazılamadı: {Message}", ex.Message);
            }
        }
    }

    private JsonObject Load()
    {
        try
        {
            if (File.Exists(_path) && JsonNode.Parse(File.ReadAllText(_path)) is JsonObject obj)
            {
                return obj;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            _logger.LogWarning("state.json okunamadı, boş başlıyor: {Message}", ex.Message);
        }

        return new JsonObject();
    }
}
