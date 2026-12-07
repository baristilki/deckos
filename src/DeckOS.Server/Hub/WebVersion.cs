using System.Security.Cryptography;
using System.Text;

namespace DeckOS.Server.Hub;

/// <summary>
/// web\ klasöründeki dosyaların parmak izi (yol + boyut + değişme saati). "hello" mesajıyla gider:
/// panel yeniden bağlandığında farklıysa sayfayı yeniler. Birkaç saniye önbelleklenir.
/// </summary>
public sealed class WebVersion(AppPaths paths)
{
    private readonly Lock _lock = new();
    private string? _value;
    private long _computedAt;

    public string? Current
    {
        get
        {
            lock (_lock)
            {
                if (_value is null || Environment.TickCount64 - _computedAt > 5000)
                {
                    _value = Compute();
                    _computedAt = Environment.TickCount64;
                }

                return _value;
            }
        }
    }

    private string? Compute()
    {
        if (paths.WebRoot is not { } root || !Directory.Exists(root))
        {
            return null;
        }

        try
        {
            var text = new StringBuilder();
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                         .Where(f => f.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
                                     f.EndsWith(".css", StringComparison.OrdinalIgnoreCase) ||
                                     f.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                         .Order(StringComparer.OrdinalIgnoreCase))
            {
                var info = new FileInfo(file);
                text.Append(Path.GetRelativePath(root, file)).Append('|').Append(info.Length).Append('|')
                    .Append(info.LastWriteTimeUtc.Ticks).Append('\n');
            }

            return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..12].ToLowerInvariant();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
