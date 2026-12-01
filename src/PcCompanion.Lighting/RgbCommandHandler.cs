using System.Text.Json;
using PcCompanion.Core.Commands;

namespace PcCompanion.Lighting;

/// <summary>
/// Tüm komutlarda isteğe bağlı "device" (cihaz adı); verilmezse tüm cihazlar.
/// rgb.color {hex} | rgb.brightness {value 5-100} | rgb.effect {name: "static" ya da cihazın mod adı}
/// rgb.power {on?: bool — yoksa tersine çevir} | rgb.off | rgb.on | rgb.speed {value: 0,25–4} (yazılım efektleri, tüm cihazlar)
/// rgb.link {device, linked} — cihaz "Tümü" komutlarını izlesin mi (kilit)
/// </summary>
public sealed class RgbCommandHandler(RgbService rgb) : ICommandHandler
{
    public string Prefix => "rgb.";

    public async ValueTask<CommandResult> HandleAsync(CommandRequest request, CancellationToken cancellationToken)
    {
        var args = request.Args;
        var device = TryString(args, "device", out var d) && d.Length > 0 ? d : null;
        string? error;
        switch (request.Action)
        {
            case "rgb.color" when TryString(args, "hex", out var hex):
                error = await rgb.SetColorAsync(hex, device);
                break;
            case "rgb.brightness" when TryInt(args, "value", out var value):
                error = await rgb.SetBrightnessAsync(value, device);
                break;
            case "rgb.effect" when TryString(args, "name", out var name):
                error = await rgb.SetEffectAsync(name, device);
                break;
            case "rgb.power":
                bool? on = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("on", out var o)
                           && o.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? o.GetBoolean()
                    : null;
                error = await rgb.SetPowerAsync(on, device);
                break;
            case "rgb.off":
                error = await rgb.SetPowerAsync(false, device);
                break;
            case "rgb.on":
                error = await rgb.SetPowerAsync(true, device);
                break;
            case "rgb.link" when device is not null && args.TryGetProperty("linked", out var lk)
                                 && lk.ValueKind is JsonValueKind.True or JsonValueKind.False:
                error = await rgb.SetLinkedAsync(device, lk.GetBoolean());
                break;
            case "rgb.speed" when args.ValueKind == JsonValueKind.Object && args.TryGetProperty("value", out var sp) && sp.TryGetDouble(out var speed):
                error = await rgb.SetSpeedAsync(speed); // tüm cihazlar (senkron kalsınlar)
                break;
            case "rgb.color" or "rgb.brightness" or "rgb.effect":
                return CommandResult.Fail("bad_args", "Eksik veya hatalı parametre.");
            default:
                return CommandResult.Fail("unknown_action", $"Bilinmeyen komut: {request.Action}");
        }

        return error is null ? CommandResult.Success() : CommandResult.Fail("rgb_failed", error);
    }

    private static bool TryString(JsonElement args, string name, out string value)
    {
        value = string.Empty;
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var e) || e.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = e.GetString()!;
        return true;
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
