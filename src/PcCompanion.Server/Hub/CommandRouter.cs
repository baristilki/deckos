using PcCompanion.Core.Commands;

namespace PcCompanion.Server.Hub;

/// <summary>"media.playPause" gibi bir action'ı, önek eşleşmesi en uzun olan handler'a yönlendirir.</summary>
public sealed class CommandRouter
{
    private readonly ICommandHandler[] _handlers;
    private readonly ILogger<CommandRouter> _logger;

    public CommandRouter(IEnumerable<ICommandHandler> handlers, ILogger<CommandRouter> logger)
    {
        _handlers = handlers.OrderByDescending(h => h.Prefix.Length).ToArray();
        _logger = logger;
    }

    public async Task<CommandResult> ExecuteAsync(CommandRequest request, CancellationToken cancellationToken)
    {
        foreach (var handler in _handlers)
        {
            if (!request.Action.StartsWith(handler.Prefix, StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                return await handler.HandleAsync(request, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return CommandResult.Fail("cancelled", "Bağlantı kapandı.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Komut hatası: {Action}", request.Action);
                return CommandResult.Fail("internal_error", ex.Message);
            }
        }

        return CommandResult.Fail("unknown_action", $"Bilinmeyen komut: {request.Action}");
    }
}
