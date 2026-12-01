using System.Text.Json;
using PcCompanion.Core.Commands;

namespace PcCompanion.Hardware.Fans;

/// <summary>
/// fan.set {id, percent} | fan.auto {id} | fan.preset {name: quiet|balanced|performance|max} | fan.allAuto
/// Komut kuyruğa girer, sensör döngüsünde (≈1 sn içinde) uygulanır; sonuç "fans" topic'inde görünür.
/// </summary>
public sealed class FanCommandHandler(FanService fans) : ICommandHandler
{
    private static readonly Dictionary<string, int> Presets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["quiet"] = 35,
        ["balanced"] = 55,
        ["performance"] = 75,
        ["max"] = 100,
    };

    public string Prefix => "fan.";

    public ValueTask<CommandResult> HandleAsync(CommandRequest request, CancellationToken cancellationToken)
    {
        if (fans.NotControllableReason is { } reason)
        {
            return Result(CommandResult.Fail("not_controllable", reason));
        }

        var args = request.Args;
        switch (request.Action)
        {
            case "fan.set" when TryString(args, "id", out var id) && TryInt(args, "percent", out var percent):
                fans.RequestSet(id, percent);
                return Result(CommandResult.Success());
            case "fan.auto" when TryString(args, "id", out var autoId):
                fans.RequestAuto(autoId);
                return Result(CommandResult.Success());
            case "fan.preset" when TryString(args, "name", out var name):
                if (name.Equals("auto", StringComparison.OrdinalIgnoreCase))
                {
                    fans.RequestAllAuto();
                    return Result(CommandResult.Success());
                }

                if (!Presets.TryGetValue(name, out var preset))
                {
                    return Result(CommandResult.Fail("bad_args", $"Bilinmeyen hazır ayar: {name}"));
                }

                fans.RequestPreset(preset);
                return Result(CommandResult.Success());
            case "fan.allAuto":
                fans.RequestAllAuto();
                return Result(CommandResult.Success());
            case "fan.set" or "fan.auto" or "fan.preset":
                return Result(CommandResult.Fail("bad_args", "Eksik veya hatalı parametre."));
            default:
                return Result(CommandResult.Fail("unknown_action", $"Bilinmeyen komut: {request.Action}"));
        }
    }

    private static ValueTask<CommandResult> Result(CommandResult result) => ValueTask.FromResult(result);

    private static bool TryString(JsonElement args, string name, out string value)
    {
        value = string.Empty;
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var e) || e.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = e.GetString()!;
        return value.Length > 0;
    }

    private static bool TryInt(JsonElement args, string name, out int value)
    {
        value = 0;
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var e) || !e.TryGetDouble(out var d))
        {
            return false;
        }

        value = (int)Math.Round(d);
        return true;
    }
}
