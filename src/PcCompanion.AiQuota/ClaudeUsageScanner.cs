using System.Text;
using System.Text.Json;

namespace PcCompanion.AiQuota;

/// <summary>Claude kartı. Tokens = girdi + çıktı + önbelleğe yazma (önbellekten okuma hariç: çok ucuz ve sayıyı şişirir).</summary>
public sealed record ClaudeQuota(
    bool Active,
    long? BlockStart,
    long? ResetsAt,
    long Tokens,
    long OutputTokens,
    int Messages,
    double? Percent,
    long WeekTokens,
    int WeekMessages,
    long? LastActivity,
    string? Model,
    ClaudeLimits? Limits = null);

/// <param name="UsedPercent">0–100.</param>
/// <param name="ResetsAt">Unix ms.</param>
public sealed record ClaudeWindow(double UsedPercent, long? ResetsAt);

/// <summary>
/// Claude aboneliğinin gerçek limit kullanımı (Claude Code'un /usage'da gösterdiği): 5 saatlik ve haftalık %.
/// Claude Code bunu durum satırı (statusLine) komutuna verir; tools\claude-statusline.ps1 dosyaya yazar.
/// </summary>
public sealed record ClaudeLimits(ClaudeWindow? FiveHour, ClaudeWindow? Week, long ObservedAt);

/// <summary>
/// ~/.claude/projects/**/*.jsonl kayıtlarını artımlı okur (her dosyada kaldığı yerden).
/// 5 saatlik pencere (ccusage ile aynı mantık): ilk mesajın saat başından başlar, 5 saat sürer;
/// pencere bittikten ya da 5 saatlik boşluktan sonraki ilk mesaj yeni pencere açar.
/// Kayıtlar ekran görüntüleri yüzünden yüzlerce MB olabilir: satırlar JSON'a çevrilmeden önce
/// bayt düzeyinde elenir.
/// </summary>
public sealed class ClaudeUsageScanner
{
    private static readonly TimeSpan Retention = TimeSpan.FromDays(8);
    private static readonly TimeSpan BlockLength = TimeSpan.FromHours(5);
    private static readonly byte[] UsageMarker = "\"usage\""u8.ToArray();
    private static readonly byte[] AssistantMarker = "\"assistant\""u8.ToArray();

    private readonly Dictionary<string, long> _offsets = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _seen = [];
    private readonly List<Entry> _entries = [];

    public bool Exists(string claudeDir) => Directory.Exists(Path.Combine(claudeDir, "projects"));

    public ClaudeQuota Scan(string claudeDir, long? blockTokenLimit, DateTimeOffset now)
    {
        var projects = Path.Combine(claudeDir, "projects");
        var cutoff = now - Retention;

        foreach (var file in Directory.EnumerateFiles(projects, "*.jsonl", SearchOption.AllDirectories))
        {
            var info = new FileInfo(file);
            if (info.LastWriteTimeUtc < cutoff.UtcDateTime)
            {
                continue;
            }

            var offset = _offsets.GetValueOrDefault(file);
            if (info.Length < offset)
            {
                offset = 0; // dosya kısaldı / yeniden yazıldı
            }

            if (info.Length > offset)
            {
                _offsets[file] = ReadFrom(file, offset, cutoff);
            }
        }

        _entries.RemoveAll(e => e.Time < cutoff);
        _entries.Sort((a, b) => a.Time.CompareTo(b.Time));
        return Summarize(now, blockTokenLimit);
    }

    /// <summary>Yalnız tam satırları işler; yarım yazılmış son satır bir sonraki taramaya kalır.</summary>
    private long ReadFrom(string file, long offset, DateTimeOffset cutoff)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.Seek(offset, SeekOrigin.Begin);

            var buffer = new byte[1 << 20];
            var carry = new MemoryStream(); // parça sınırına denk gelen satırın baş kısmı
            var chunkStart = offset;        // buffer[0]'ın dosyadaki konumu
            var position = offset;          // son tam satırın bittiği yer (bir sonraki tarama buradan başlar)
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                var span = buffer.AsSpan(0, read);
                var consumed = 0;
                while (true)
                {
                    var rest = span[consumed..];
                    var newline = rest.IndexOf((byte)'\n');
                    if (newline < 0)
                    {
                        break;
                    }

                    if (carry.Length > 0)
                    {
                        carry.Write(rest[..newline]);
                        ProcessLine(carry.GetBuffer().AsSpan(0, (int)carry.Length), cutoff);
                        carry.SetLength(0);
                    }
                    else
                    {
                        ProcessLine(rest[..newline], cutoff);
                    }

                    consumed += newline + 1;
                    position = chunkStart + consumed;
                }

                carry.Write(span[consumed..]);
                chunkStart += read;
            }

            // carry'de kalan: henüz satır sonu yazılmamış yarım satır; sonraki taramada baştan okunur.
            return position;
        }
        catch (IOException)
        {
            return offset;
        }
    }

    private void ProcessLine(ReadOnlySpan<byte> line, DateTimeOffset cutoff)
    {
        if (line.IndexOf(UsageMarker) < 0 || line.IndexOf(AssistantMarker) < 0)
        {
            return;
        }

        try
        {
            var reader = new Utf8JsonReader(line);
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var type) || type.GetString() != "assistant"
                || !root.TryGetProperty("message", out var message)
                || !message.TryGetProperty("usage", out var usage)
                || !root.TryGetProperty("timestamp", out var ts)
                || !DateTimeOffset.TryParse(ts.GetString(), out var time)
                || time < cutoff)
            {
                return;
            }

            var model = message.TryGetProperty("model", out var m) ? m.GetString() : null;
            if (model == "<synthetic>")
            {
                return;
            }

            // Oturum devam ettirilince aynı mesaj birden fazla dosyada yer alabilir.
            var id = (message.TryGetProperty("id", out var mid) ? mid.GetString() : null)
                     + ":" + (root.TryGetProperty("requestId", out var rid) ? rid.GetString() : null);
            if (id != ":" && !_seen.Add(id))
            {
                return;
            }

            var input = Long(usage, "input_tokens");
            var output = Long(usage, "output_tokens");
            var cacheWrite = Long(usage, "cache_creation_input_tokens");
            _entries.Add(new Entry(time, input + output + cacheWrite, output, model));
        }
        catch (JsonException)
        {
            // Bozuk satırı atla.
        }
    }

    private ClaudeQuota Summarize(DateTimeOffset now, long? limit)
    {
        var weekStart = now - TimeSpan.FromDays(7);
        long weekTokens = 0;
        var weekMessages = 0;

        DateTimeOffset? blockStart = null;
        DateTimeOffset last = default;
        long blockTokens = 0, blockOutput = 0;
        var blockMessages = 0;
        string? lastModel = null;

        foreach (var e in _entries)
        {
            if (e.Time >= weekStart)
            {
                weekTokens += e.Tokens;
                weekMessages++;
            }

            if (blockStart is null || e.Time >= blockStart.Value + BlockLength || e.Time - last > BlockLength)
            {
                blockStart = FloorHour(e.Time);
                blockTokens = blockOutput = 0;
                blockMessages = 0;
            }

            blockTokens += e.Tokens;
            blockOutput += e.OutputTokens;
            blockMessages++;
            last = e.Time;
            lastModel = e.Model ?? lastModel;
        }

        var active = blockStart is not null && now < blockStart.Value + BlockLength;
        return new ClaudeQuota(
            Active: active,
            BlockStart: active ? blockStart!.Value.ToUnixTimeMilliseconds() : null,
            ResetsAt: active ? (blockStart!.Value + BlockLength).ToUnixTimeMilliseconds() : null,
            Tokens: active ? blockTokens : 0,
            OutputTokens: active ? blockOutput : 0,
            Messages: active ? blockMessages : 0,
            Percent: active && limit is > 0 ? Math.Round(100.0 * blockTokens / limit.Value, 1) : null,
            WeekTokens: weekTokens,
            WeekMessages: weekMessages,
            LastActivity: _entries.Count > 0 ? _entries[^1].Time.ToUnixTimeMilliseconds() : null,
            Model: lastModel);
    }

    private static DateTimeOffset FloorHour(DateTimeOffset t) =>
        new(t.Year, t.Month, t.Day, t.Hour, 0, 0, t.Offset);

    private static long Long(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out var v) ? v : 0;

    private sealed record Entry(DateTimeOffset Time, long Tokens, long OutputTokens, string? Model);
}
