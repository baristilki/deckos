using System.Text.Json;
using PcCompanion.Core.Messaging;

namespace PcCompanion.Core.Commands;

/// <param name="Id">İstemcinin verdiği istek kimliği; cevapta aynen döner.</param>
/// <param name="Action">Ör. "media.playPause".</param>
/// <param name="Args">"args" alanı; yoksa <c>default</c> (ValueKind = Undefined).</param>
/// <param name="ClientId">Komutu gönderen bağlantı.</param>
public sealed record CommandRequest(string? Id, string Action, JsonElement Args, string ClientId);

public sealed record CommandResult(bool Ok, object? Data, ErrorInfo? Error)
{
    public static CommandResult Success(object? data = null) => new(true, data, null);

    public static CommandResult Fail(string code, string message) => new(false, null, new ErrorInfo(code, message));
}

/// <summary>
/// Bir önek altındaki komutları işler (ör. Prefix = "media." → "media.next", "media.volume").
/// Aynı anda birden fazla çağrı gelebilir; handler thread-safe olmalı.
/// </summary>
public interface ICommandHandler
{
    string Prefix { get; }

    ValueTask<CommandResult> HandleAsync(CommandRequest request, CancellationToken cancellationToken);
}
