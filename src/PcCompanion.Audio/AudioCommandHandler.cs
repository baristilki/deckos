using System.Text.Json;
using PcCompanion.Core.Commands;

namespace PcCompanion.Audio;

/// <summary>
/// audio.setVolume {value} | audio.stepVolume {delta} | audio.toggleMute | audio.setMute {muted}
/// audio.toggleMic | audio.setMic {muted}
/// </summary>
public sealed class AudioCommandHandler(AudioService audio) : ICommandHandler
{
    public string Prefix => "audio.";

    public ValueTask<CommandResult> HandleAsync(CommandRequest request, CancellationToken cancellationToken)
    {
        var args = request.Args;
        switch (request.Action)
        {
            case "audio.setVolume" when TryInt(args, "value", out var value):
                audio.SetVolume(value);
                return Ok();
            case "audio.stepVolume" when TryInt(args, "delta", out var delta):
                audio.StepVolume(delta);
                return Ok();
            case "audio.toggleMute":
                audio.SetMuted(null);
                return Ok();
            case "audio.setMute" when TryBool(args, "muted", out var muted):
                audio.SetMuted(muted);
                return Ok();
            case "audio.toggleMic":
                return Mic(audio.SetMicMuted(null));
            case "audio.setMic" when TryBool(args, "muted", out var micMuted):
                return Mic(audio.SetMicMuted(micMuted));
            case "audio.setVolume" or "audio.stepVolume" or "audio.setMute" or "audio.setMic":
                return ValueTask.FromResult(CommandResult.Fail("bad_args", "Eksik veya hatalı parametre."));
            default:
                return ValueTask.FromResult(CommandResult.Fail("unknown_action", $"Bilinmeyen komut: {request.Action}"));
        }
    }

    private static ValueTask<CommandResult> Ok() => ValueTask.FromResult(CommandResult.Success());

    private static ValueTask<CommandResult> Mic(bool? muted) => ValueTask.FromResult(muted is null
        ? CommandResult.Fail("no_mic", "Mikrofon bulunamadı.")
        : CommandResult.Success(new { micMuted = muted }));

    private static bool TryInt(JsonElement args, string name, out int value)
    {
        value = 0;
        if (args.ValueKind != JsonValueKind.Object
            || !args.TryGetProperty(name, out var e)
            || e.ValueKind != JsonValueKind.Number
            || !e.TryGetDouble(out var d))
        {
            return false;
        }

        value = (int)Math.Round(d);
        return true;
    }

    private static bool TryBool(JsonElement args, string name, out bool value)
    {
        value = false;
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var e))
        {
            return false;
        }

        if (e.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            value = e.GetBoolean();
            return true;
        }

        return false;
    }
}
