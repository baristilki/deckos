using System.Text.Json;
using PcCompanion.Core.Commands;

namespace PcCompanion.Media;

/// <summary>media.playPause | media.play | media.pause | media.next | media.previous | media.seek {seconds}</summary>
public sealed class MediaCommandHandler(MediaService media) : ICommandHandler
{
    public string Prefix => "media.";

    public async ValueTask<CommandResult> HandleAsync(CommandRequest request, CancellationToken cancellationToken)
    {
        var session = media.CurrentSession;
        if (session is null)
        {
            return CommandResult.Fail("no_media", "Çalan medya yok.");
        }

        var ok = request.Action switch
        {
            "media.playPause" => await session.TryTogglePlayPauseAsync(),
            "media.play" => await session.TryPlayAsync(),
            "media.pause" => await session.TryPauseAsync(),
            "media.next" => await session.TrySkipNextAsync(),
            "media.previous" => await session.TrySkipPreviousAsync(),
            "media.seek" => await SeekAsync(session, request.Args),
            _ => (bool?)null,
        };

        if (ok is null)
        {
            return CommandResult.Fail("unknown_action", $"Bilinmeyen komut: {request.Action}");
        }

        media.RequestRefresh();
        return ok.Value
            ? CommandResult.Success()
            : CommandResult.Fail("rejected", "Uygulama bu komutu kabul etmedi.");
    }

    private static async Task<bool> SeekAsync(Windows.Media.Control.GlobalSystemMediaTransportControlsSession session, JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object
            || !args.TryGetProperty("seconds", out var s)
            || !s.TryGetDouble(out var seconds)
            || seconds < 0)
        {
            return false;
        }

        var start = session.GetTimelineProperties().StartTime;
        return await session.TryChangePlaybackPositionAsync((start + TimeSpan.FromSeconds(seconds)).Ticks);
    }
}
