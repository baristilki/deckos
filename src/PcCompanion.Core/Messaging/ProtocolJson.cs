using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PcCompanion.Core.Messaging;

/// <summary>Protokol sürümü ve tüm mesajlar için ortak JSON ayarları.</summary>
public static class ProtocolJson
{
    public const int Version = 1;

    /// <summary>camelCase, null alanlar yazılmaz, ° gibi karakterler kaçışsız (istemci JSON.parse ile okur, HTML'e gömülmez).</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static byte[] Serialize<T>(T message) => JsonSerializer.SerializeToUtf8Bytes(message, Options);
}
