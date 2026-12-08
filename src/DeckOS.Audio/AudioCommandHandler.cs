using System.Text.Json;
using DeckOS.Core.Commands;

namespace DeckOS.Audio;

/// <summary>
/// audio.setVolume {value} | audio.stepVolume {delta} | audio.toggleMute | audio.setMute {muted}
/// audio.toggleMic | audio.setMic {muted}
/// audio.toggleAppMute {app} | audio.setAppMute {app, muted} | audio.setAppVolume {app, value}
///   — tek programın sesi (app: işlem adı, ör. "chrome"; "mixer" topic'indeki key)
/// audio.cycleOutput {names?: [..]} — varsayılan çıkışı sıradaki cihaza geçirir (names boşsa tüm cihazlar)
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
            case "audio.toggleAppMute" when TryString(args, "app", out var app):
                return AppMute(audio.SetAppMuted(app, null));
            case "audio.setAppMute" when TryString(args, "app", out var app2) && TryBool(args, "muted", out var appMuted):
                return AppMute(audio.SetAppMuted(app2, appMuted));
            case "audio.setAppVolume" when TryString(args, "app", out var app3) && TryInt(args, "value", out var appVolume):
                return ValueTask.FromResult(audio.SetAppVolume(app3, appVolume)
                    ? CommandResult.Success()
                    : CommandResult.Fail("no_session", "Bu program şu an ses çalmıyor."));
            case "audio.cycleOutput":
            {
                var names = new List<string>();
                if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("names", out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    names.AddRange(list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(e.GetString())).Select(e => e.GetString()!));
                }

                var output = audio.CycleOutput(names);
                return ValueTask.FromResult(output is null
                    ? CommandResult.Fail("no_device", "Seçili ses cihazlarından hiçbiri bağlı değil.")
                    : CommandResult.Success(new { output }));
            }
            case "audio.setVolume" or "audio.stepVolume" or "audio.setMute" or "audio.setMic" or "audio.toggleAppMute" or "audio.setAppMute" or "audio.setAppVolume":
                return ValueTask.FromResult(CommandResult.Fail("bad_args", "Eksik veya hatalı parametre."));
            default:
                return ValueTask.FromResult(CommandResult.Fail("unknown_action", $"Bilinmeyen komut: {request.Action}"));
        }
    }

    private static ValueTask<CommandResult> Ok() => ValueTask.FromResult(CommandResult.Success());

    private static ValueTask<CommandResult> Mic(bool? muted) => ValueTask.FromResult(muted is null
        ? CommandResult.Fail("no_mic", "Mikrofon bulunamadı.")
        : CommandResult.Success(new { micMuted = muted }));

    private static ValueTask<CommandResult> AppMute(bool? muted) => ValueTask.FromResult(muted is null
        ? CommandResult.Fail("no_session", "Bu program şu an ses çalmıyor.")
        : CommandResult.Success(new { muted }));

    private static bool TryString(JsonElement args, string name, out string value)
    {
        value = "";
        if (args.ValueKind != JsonValueKind.Object
            || !args.TryGetProperty(name, out var e)
            || e.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(e.GetString()))
        {
            return false;
        }

        value = e.GetString()!.Trim().ToLowerInvariant();
        if (value.EndsWith(".exe", StringComparison.Ordinal))
        {
            value = value[..^4];
        }

        return true;
    }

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
