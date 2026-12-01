using System.Text.Json;

namespace PcCompanion.AiQuota;

/// <param name="UsedPercent">0–100.</param>
/// <param name="WindowMinutes">Pencere süresi (300 = 5 saat, 10080 = 1 hafta, 43200 = 30 gün).</param>
/// <param name="ResetsAt">Unix ms.</param>
public sealed record CodexWindow(double UsedPercent, int? WindowMinutes, long? ResetsAt);

/// <summary>Codex kartı. Değerler Codex'in son isteğinde sunucudan dönen gerçek limitlerdir.</summary>
public sealed record CodexQuota(string? Plan, CodexWindow? Primary, CodexWindow? Secondary, long ObservedAt);

/// <summary>
/// ~/.codex/sessions/**/rollout-*.jsonl içindeki son dolu "rate_limits" kaydını bulur.
/// Yalnız değişen dosyalar yeniden okunur. Pencere süresi dolmuşsa kullanım 0 sayılır.
/// </summary>
public sealed class CodexUsageReader
{
    private const int FilesToCheck = 10;

    private readonly Dictionary<string, DateTime> _checked = new(StringComparer.OrdinalIgnoreCase);
    private CodexQuota? _last;

    public bool Exists(string codexDir) => Directory.Exists(Path.Combine(codexDir, "sessions"));

    public CodexQuota? Read(string codexDir, DateTimeOffset now)
    {
        var files = Directory.EnumerateFiles(Path.Combine(codexDir, "sessions"), "rollout-*.jsonl", SearchOption.AllDirectories)
            .Select(f => new FileInfo(f))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Take(FilesToCheck);

        foreach (var file in files)
        {
            if (_checked.TryGetValue(file.FullName, out var seen) && seen == file.LastWriteTimeUtc)
            {
                // Bu dosya ve daha eskileri zaten okundu.
                break;
            }

            _checked[file.FullName] = file.LastWriteTimeUtc;
            if (LastRateLimits(file.FullName) is { } quota && (_last is null || quota.ObservedAt >= _last.ObservedAt))
            {
                _last = quota;
                break;
            }
        }

        return _last is null ? null : ApplyResets(_last, now);
    }

    private static CodexQuota? LastRateLimits(string path)
    {
        CodexQuota? found = null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                if (!line.Contains("\"rate_limits\":{", StringComparison.Ordinal))
                {
                    continue;
                }

                if (Parse(line) is { } quota)
                {
                    found = quota;
                }
            }
        }
        catch (IOException)
        {
        }

        return found;
    }

    private static CodexQuota? Parse(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("payload", out var payload)
                || !payload.TryGetProperty("rate_limits", out var limits)
                || limits.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var observed = root.TryGetProperty("timestamp", out var ts) && DateTimeOffset.TryParse(ts.GetString(), out var t)
                ? t
                : DateTimeOffset.UtcNow;

            return new CodexQuota(
                limits.TryGetProperty("plan_type", out var plan) && plan.ValueKind == JsonValueKind.String ? plan.GetString() : null,
                Window(limits, "primary", observed),
                Window(limits, "secondary", observed),
                observed.ToUnixTimeMilliseconds());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static CodexWindow? Window(JsonElement limits, string name, DateTimeOffset observed)
    {
        if (!limits.TryGetProperty(name, out var w) || w.ValueKind != JsonValueKind.Object
            || !w.TryGetProperty("used_percent", out var used) || !used.TryGetDouble(out var percent))
        {
            return null;
        }

        int? minutes = w.TryGetProperty("window_minutes", out var wm) && wm.TryGetInt32(out var m) ? m : null;

        // Yeni sürümler "resets_at" (unix sn), eskiler "resets_in_seconds" (kayıt anına göre) yazar.
        long? resetsAt = null;
        if (w.TryGetProperty("resets_at", out var ra) && ra.TryGetInt64(out var at))
        {
            resetsAt = at * 1000;
        }
        else if (w.TryGetProperty("resets_in_seconds", out var rin) && rin.TryGetInt64(out var inSeconds))
        {
            resetsAt = (observed + TimeSpan.FromSeconds(inSeconds)).ToUnixTimeMilliseconds();
        }

        return new CodexWindow(Math.Round(percent, 1), minutes, resetsAt);
    }

    /// <summary>Sıfırlanma anı geçmişse o pencere boşalmıştır (Codex yeni istek atana kadar kayıt güncellenmez).</summary>
    private static CodexQuota ApplyResets(CodexQuota quota, DateTimeOffset now)
    {
        var nowMs = now.ToUnixTimeMilliseconds();
        return quota with
        {
            Primary = Reset(quota.Primary, nowMs),
            Secondary = Reset(quota.Secondary, nowMs),
        };

        static CodexWindow? Reset(CodexWindow? w, long nowMs) =>
            w is { ResetsAt: { } at } && at <= nowMs ? w with { UsedPercent = 0, ResetsAt = null } : w;
    }
}
