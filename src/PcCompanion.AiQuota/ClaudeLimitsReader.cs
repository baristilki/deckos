using System.Text.Json;

namespace PcCompanion.AiQuota;

/// <summary>
/// tools\claude-statusline.ps1'in yazdığı dosyayı okur: Claude Code'un statusLine girdisindeki
/// rate_limits.five_hour / seven_day (used_percentage 0–100, resets_at Unix saniye). Kimlik bilgisine dokunulmaz.
/// Sıfırlanma zamanı geçmiş pencere 0 sayılır (Claude Code da o pencereyi düşürür).
/// </summary>
public static class ClaudeLimitsReader
{
    public static ClaudeLimits? Read(string path, DateTimeOffset now)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            if (!root.TryGetProperty("rate_limits", out var limits) || limits.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var observed = root.TryGetProperty("at", out var at) && at.TryGetInt64(out var ms)
                ? ms
                : new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds();
            var five = Window(limits, "five_hour", now);
            var week = Window(limits, "seven_day", now);
            return five is null && week is null ? null : new ClaudeLimits(five, week, observed);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static ClaudeWindow? Window(JsonElement limits, string name, DateTimeOffset now)
    {
        if (!limits.TryGetProperty(name, out var w) || w.ValueKind != JsonValueKind.Object
            || !w.TryGetProperty("used_percentage", out var p) || !p.TryGetDouble(out var percent))
        {
            return null;
        }

        long? resets = w.TryGetProperty("resets_at", out var r) && r.TryGetInt64(out var seconds) ? seconds * 1000 : null;
        if (resets is { } at && at <= now.ToUnixTimeMilliseconds())
        {
            return new ClaudeWindow(0, null); // pencere sıfırlandı
        }

        return new ClaudeWindow(Math.Clamp(percent, 0, 100), resets);
    }
}
