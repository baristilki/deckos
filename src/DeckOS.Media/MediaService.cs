using System.Security.Cryptography;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using DeckOS.Core.Messaging;
using Windows.Media.Control;
using GsmtcManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using GsmtcSession = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace DeckOS.Media;

/// <summary>"media" topic'i. Konum (position) <see cref="PositionAt"/> anındaki değerdir; istemci çalarken ileri sayar.</summary>
public sealed record MediaSnapshot(
    bool Active,
    string? App,
    string? Title,
    string? Artist,
    string? Album,
    string Status,
    bool CanPlayPause,
    bool CanNext,
    bool CanPrevious,
    bool CanSeek,
    double? Position,
    double? Duration,
    long PositionAt,
    string? Cover,
    string? AudioApp = null);

/// <summary>
/// Windows'un o an "aktif" medya oturumunu (Spotify, Chrome'da YouTube...) izler ve yayınlar.
/// Kapak görseli /api/media/cover?v=özet adresinden verilir (özet değişince istemci yeniden ister).
/// </summary>
public sealed class MediaService(IEventBus bus, ILogger<MediaService> logger) : BackgroundService
{
    public const string Topic = "media";

    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly Lock _coverLock = new();
    private readonly YouTubeArt _youtube = new(logger);
    private GsmtcManager? _manager;
    private GsmtcSession? _session;
    private Timer? _debounce;
    private byte[]? _coverBytes;
    private string _coverType = "image/jpeg";
    private string? _coverVersion;

    /// <summary>Komutların uygulanacağı oturum (yoksa null).</summary>
    public GsmtcSession? CurrentSession => _session;

    public (byte[] Bytes, string ContentType)? Cover
    {
        get
        {
            lock (_coverLock)
            {
                return _coverBytes is null ? null : (_coverBytes, _coverType);
            }
        }
    }

    public void RequestRefresh() => _debounce?.Change(150, Timeout.Infinite);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        try
        {
            _manager = await GsmtcManager.RequestAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning("Medya kontrolü kullanılamıyor (Windows 10 2004+ gerekir): {Message}", ex.Message);
            bus.PublishState(Topic, Empty());
            return;
        }

        _debounce = new Timer(_ => _ = RefreshAsync());
        _manager.CurrentSessionChanged += (_, _) => { Bind(); RequestRefresh(); };
        Bind();
        await RefreshAsync();

        // Olaylar asıl kaynak; bazı uygulamalar olay atlıyor, 5 sn'de bir güvenlik yenilemesi.
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RefreshAsync();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public override void Dispose()
    {
        _debounce?.Dispose();
        _refreshLock.Dispose();
        base.Dispose();
    }

    private void Bind()
    {
        var session = _manager?.GetCurrentSession();
        if (ReferenceEquals(session, _session))
        {
            return;
        }

        if (_session is not null)
        {
            _session.MediaPropertiesChanged -= OnChanged;
            _session.PlaybackInfoChanged -= OnChanged;
            _session.TimelinePropertiesChanged -= OnChanged;
        }

        _session = session;
        if (_session is not null)
        {
            _session.MediaPropertiesChanged += OnChanged;
            _session.PlaybackInfoChanged += OnChanged;
            _session.TimelinePropertiesChanged += OnChanged;
            logger.LogInformation("Medya oturumu: {App}", _session.SourceAppUserModelId);
        }
    }

    private void OnChanged(GsmtcSession sender, object args) => RequestRefresh();

    private async Task RefreshAsync()
    {
        if (!await _refreshLock.WaitAsync(0))
        {
            // Zaten yenileniyor; biraz sonra tekrar dene ki son değişiklik kaçmasın.
            RequestRefresh();
            return;
        }

        try
        {
            Bind();
            var session = _session;
            if (session is null)
            {
                SetCover(null, null);
                bus.PublishState(Topic, Empty());
                return;
            }

            var props = await session.TryGetMediaPropertiesAsync();
            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();
            var controls = playback.Controls;

            await UpdateCoverAsync(props, session.SourceAppUserModelId);

            var duration = (timeline.EndTime - timeline.StartTime).TotalSeconds;
            var hasTimeline = duration > 0.5;

            bus.PublishState(Topic, new MediaSnapshot(
                Active: true,
                App: AppNames.Friendly(session.SourceAppUserModelId),
                Title: NullIfEmpty(props?.Title),
                Artist: NullIfEmpty(props?.Artist) ?? NullIfEmpty(props?.AlbumArtist),
                Album: NullIfEmpty(props?.AlbumTitle),
                Status: playback.PlaybackStatus switch
                {
                    GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => "playing",
                    GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => "paused",
                    _ => "stopped",
                },
                CanPlayPause: controls.IsPlayPauseToggleEnabled || controls.IsPlayEnabled || controls.IsPauseEnabled,
                CanNext: controls.IsNextEnabled,
                CanPrevious: controls.IsPreviousEnabled,
                CanSeek: controls.IsPlaybackPositionEnabled && hasTimeline,
                Position: hasTimeline ? Math.Round((timeline.Position - timeline.StartTime).TotalSeconds, 1) : null,
                Duration: hasTimeline ? Math.Round(duration, 1) : null,
                PositionAt: timeline.LastUpdatedTime.ToUnixTimeMilliseconds(),
                Cover: _coverVersion is null ? null : "/api/media/cover?v=" + _coverVersion,
                AudioApp: AppNames.ProcessName(session.SourceAppUserModelId)));
        }
        catch (Exception ex)
        {
            // Uygulama kapanırken oturum nesnesi geçersizleşebilir; sonraki olayda toparlanır.
            logger.LogDebug(ex, "Medya bilgisi okunamadı");
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private async Task UpdateCoverAsync(GlobalSystemMediaTransportControlsSessionMediaProperties? props, string? appId)
    {
        // Tarayıcıdaki YouTube: Windows'un verdiği küçük kapak yerine videonun büyük kapağı (bulunduysa).
        if (YouTubeArt.IsBrowser(appId) && !string.IsNullOrWhiteSpace(props?.Title)
            && _youtube.Get(props.Title.Trim(), RequestRefresh) is { } hd)
        {
            SetCover(hd, "image/jpeg");
            return;
        }

        if (props?.Thumbnail is null)
        {
            SetCover(null, null);
            return;
        }

        try
        {
            using var stream = await props.Thumbnail.OpenReadAsync();
            var contentType = string.IsNullOrEmpty(stream.ContentType) ? "image/jpeg" : stream.ContentType;
            await using var input = stream.AsStreamForRead();
            using var buffer = new MemoryStream();
            await input.CopyToAsync(buffer);
            SetCover(buffer.ToArray(), contentType);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Kapak görseli okunamadı");
            SetCover(null, null);
        }
    }

    private void SetCover(byte[]? bytes, string? contentType)
    {
        lock (_coverLock)
        {
            _coverBytes = bytes is { Length: > 0 } ? bytes : null;
            _coverType = contentType ?? "image/jpeg";
            _coverVersion = _coverBytes is null ? null : Convert.ToHexString(SHA1.HashData(_coverBytes))[..12].ToLowerInvariant();
        }
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static MediaSnapshot Empty() =>
        new(false, null, null, null, null, "stopped", false, false, false, false, null, null,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), null);
}
