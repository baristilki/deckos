using System.Text.Json;
using PcCompanion.Core.Commands;

namespace PcCompanion.Shortcuts;

/// <summary>shortcut.run {id}</summary>
public sealed class ShortcutCommandHandler(ShortcutService shortcuts) : ICommandHandler
{
    public string Prefix => "shortcut.";

    public async ValueTask<CommandResult> HandleAsync(CommandRequest request, CancellationToken cancellationToken)
    {
        if (request.Action != "shortcut.run")
        {
            return CommandResult.Fail("unknown_action", $"Bilinmeyen komut: {request.Action}");
        }

        if (request.Args.ValueKind != JsonValueKind.Object
            || !request.Args.TryGetProperty("id", out var idElement)
            || idElement.ValueKind != JsonValueKind.String)
        {
            return CommandResult.Fail("bad_args", "'id' gerekli.");
        }

        try
        {
            await shortcuts.RunAsync(idElement.GetString()!, cancellationToken);
            return CommandResult.Success();
        }
        catch (KeyNotFoundException ex)
        {
            return CommandResult.Fail("not_found", ex.Message);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or System.ComponentModel.Win32Exception)
        {
            return CommandResult.Fail("failed", ex.Message);
        }
    }
}

/// <summary>discord.toggleMute | discord.toggleDeafen | discord.reset {muted, deafened}</summary>
public sealed class DiscordCommandHandler(DiscordService discord) : ICommandHandler
{
    public string Prefix => "discord.";

    public ValueTask<CommandResult> HandleAsync(CommandRequest request, CancellationToken cancellationToken)
    {
        try
        {
            object? result = request.Action switch
            {
                "discord.toggleMute" => discord.ToggleMute(),
                "discord.toggleDeafen" => discord.ToggleDeafen(),
                "discord.reset" => discord.Reset(Flag(request.Args, "muted"), Flag(request.Args, "deafened")),
                _ => null,
            };

            return ValueTask.FromResult(result is null
                ? CommandResult.Fail("unknown_action", $"Bilinmeyen komut: {request.Action}")
                : CommandResult.Success(result));
        }
        catch (Exception ex) when (ex is FormatException or System.ComponentModel.Win32Exception)
        {
            return ValueTask.FromResult(CommandResult.Fail("failed", ex.Message));
        }
    }

    private static bool Flag(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.True;
}
