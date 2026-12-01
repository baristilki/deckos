using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PcCompanion.Core.Messaging;
using PcCompanion.Core.Settings;

namespace PcCompanion.Weather;

/// <summary>"weather" topic'inin içeriği. Hata olursa son geçerli veri <see cref="Error"/> ile yayında kalır.</summary>
public sealed record WeatherSnapshot(
    string Location,
    string? Region,
    double? Temperature,
    double? FeelsLike,
    int? Humidity,
    double? Wind,
    int? Code,
    bool IsDay,
    string? Condition,
    string? Icon,
    double? Min,
    double? Max,
    long UpdatedAt,
    string? Error);

/// <summary>
/// Open-Meteo'dan anlık hava durumunu çeker ve "weather" topic'ine yayınlar.
/// Konum adı Open-Meteo geocoding ile koordinata çevrilir (sonuç önbelleğe alınır).
/// settings.json değişince beklemeden yeniden çeker.
/// </summary>
public sealed class WeatherService : BackgroundService
{
    public const string Topic = "weather";

    private static readonly TimeSpan RetryAfterError = TimeSpan.FromMinutes(1);

    private readonly IEventBus _bus;
    private readonly ISettingsStore _settings;
    private readonly ILogger<WeatherService> _logger;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _wake = new(0);
    private readonly Dictionary<string, GeoResult> _geoCache = new(StringComparer.OrdinalIgnoreCase);
    private WeatherSnapshot? _last;

    public WeatherService(IEventBus bus, ISettingsStore settings, ILogger<WeatherService> logger)
    {
        _bus = bus;
        _settings = settings;
        _logger = logger;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("PcCompanion/0.1");
        _settings.Changed += (_, _) => Wake();
    }

    public override void Dispose()
    {
        _http.Dispose();
        _wake.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Host açılışını bekletmesin.
        await Task.Yield();

        while (!stoppingToken.IsCancellationRequested)
        {
            var options = _settings.Get<WeatherOptions>("weather");
            var delay = TimeSpan.FromMinutes(Math.Max(5, options.RefreshMinutes));

            if (options.Enabled)
            {
                if (!await RefreshAsync(options, stoppingToken))
                {
                    delay = RetryAfterError;
                }
            }

            try
            {
                // Zamanlayıcı veya ayar değişikliği, hangisi önce gelirse.
                await _wake.WaitAsync(delay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void Wake()
    {
        if (_wake.CurrentCount == 0)
        {
            _wake.Release();
        }
    }

    /// <returns>Başarılıysa true.</returns>
    private async Task<bool> RefreshAsync(WeatherOptions options, CancellationToken ct)
    {
        var location = string.IsNullOrWhiteSpace(options.Location) ? "Konum" : options.Location.Trim();
        try
        {
            var geo = options is { Latitude: { } lat, Longitude: { } lon }
                ? new GeoResult(location, null, lat, lon)
                : await GeocodeAsync(location, ct);

            if (geo is null)
            {
                PublishError(location, $"Konum bulunamadı: {location}");
                return false;
            }

            var snapshot = await FetchAsync(geo, ct);
            _last = snapshot;
            _bus.PublishState(Topic, snapshot);
            _logger.LogInformation("Hava durumu: {Location} {Temp} °C, {Condition}",
                snapshot.Location, snapshot.Temperature, snapshot.Condition);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException
                                       or KeyNotFoundException or InvalidOperationException)
        {
            if (ct.IsCancellationRequested)
            {
                return true;
            }

            _logger.LogWarning("Hava durumu alınamadı ({Location}): {Message}", location, ex.Message);
            PublishError(location, "Hava durumu alınamadı");
            return false;
        }
    }

    /// <summary>Önceki veri varsa onu hata notuyla, yoksa yalnızca hatayı yayınlar.</summary>
    private void PublishError(string location, string error)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var snapshot = _last is not null && string.Equals(_last.Location, location, StringComparison.OrdinalIgnoreCase)
            ? _last with { Error = error }
            : new WeatherSnapshot(location, null, null, null, null, null, null, true, null, null, null, null, now, error);
        _bus.PublishState(Topic, snapshot);
    }

    private async Task<GeoResult?> GeocodeAsync(string name, CancellationToken ct)
    {
        if (_geoCache.TryGetValue(name, out var cached))
        {
            return cached;
        }

        var url = "https://geocoding-api.open-meteo.com/v1/search?count=1&language=tr&format=json&name="
                  + Uri.EscapeDataString(name);
        using var document = await GetJsonAsync(url, ct);

        if (!document.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0)
        {
            return null;
        }

        var first = results[0];
        var region = first.TryGetProperty("admin1", out var admin) ? admin.GetString() : null;
        var geo = new GeoResult(
            first.GetProperty("name").GetString() ?? name,
            region,
            first.GetProperty("latitude").GetDouble(),
            first.GetProperty("longitude").GetDouble());

        _geoCache[name] = geo;
        _logger.LogInformation("Konum çözüldü: {Name} → {Resolved}, {Region} ({Lat}, {Lon})",
            name, geo.Name, geo.Region, geo.Latitude, geo.Longitude);
        return geo;
    }

    private async Task<WeatherSnapshot> FetchAsync(GeoResult geo, CancellationToken ct)
    {
        // Invariant: Türkçe kültürde 41,02 değil 41.02 yazılmalı.
        var url = FormattableString.Invariant(
                      $"https://api.open-meteo.com/v1/forecast?latitude={geo.Latitude}&longitude={geo.Longitude}")
                  + "&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,is_day,wind_speed_10m"
                  + "&daily=temperature_2m_max,temperature_2m_min&forecast_days=1&timezone=auto";

        using var document = await GetJsonAsync(url, ct);
        var current = document.RootElement.GetProperty("current");
        var daily = document.RootElement.GetProperty("daily");

        var code = current.GetProperty("weather_code").GetInt32();
        var isDay = current.GetProperty("is_day").GetInt32() == 1;
        var (condition, icon) = WeatherCodes.Describe(code, isDay);

        return new WeatherSnapshot(
            geo.Name,
            geo.Region,
            Round(current, "temperature_2m"),
            Round(current, "apparent_temperature"),
            current.TryGetProperty("relative_humidity_2m", out var h) && h.ValueKind == JsonValueKind.Number ? h.GetInt32() : null,
            Round(current, "wind_speed_10m"),
            code,
            isDay,
            condition,
            icon,
            FirstRounded(daily, "temperature_2m_min"),
            FirstRounded(daily, "temperature_2m_max"),
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            null);
    }

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        using var response = await _http.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    private static double? Round(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number ? Math.Round(e.GetDouble(), 1) : null;

    private static double? FirstRounded(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array && arr.GetArrayLength() > 0
        && arr[0].ValueKind == JsonValueKind.Number
            ? Math.Round(arr[0].GetDouble(), 1)
            : null;

    private sealed record GeoResult(string Name, string? Region, double Latitude, double Longitude);
}
