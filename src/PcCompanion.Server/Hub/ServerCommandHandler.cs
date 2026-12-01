using PcCompanion.Core.Commands;

namespace PcCompanion.Server.Hub;

/// <summary>"server." komutları. Şimdilik komut yolunu uçtan uca test etmeye yarar.</summary>
public sealed class ServerCommandHandler(ServerInfo info, ConnectionManager connections) : ICommandHandler
{
    public string Prefix => "server.";

    public ValueTask<CommandResult> HandleAsync(CommandRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(request.Action switch
        {
            "server.info" => CommandResult.Success(new
            {
                server = info.ToIdentity(),
                clients = connections.Count,
            }),
            _ => CommandResult.Fail("unknown_action", $"Bilinmeyen komut: {request.Action}"),
        });
}
