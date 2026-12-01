namespace PcCompanion.AiQuota;

/// <summary>config/settings.json → "ai".</summary>
public sealed class AiQuotaOptions
{
    /// <summary>Claude Code klasörü (içinde projects/*.jsonl).</summary>
    public string ClaudeDir { get; set; } = "%USERPROFILE%\\.claude";

    /// <summary>Codex klasörü (içinde sessions/**/rollout-*.jsonl).</summary>
    public string CodexDir { get; set; } = "%USERPROFILE%\\.codex";

    /// <summary>
    /// İsteğe bağlı: 5 saatlik pencere için token bütçesi. Verilirse Claude kartında yüzde gösterilir.
    /// Anthropic planların kesin limitini yayınlamadığı için varsayılan yok.
    /// </summary>
    public long? ClaudeBlockTokenLimit { get; set; }

    /// <summary>
    /// Claude limit yüzdelerinin dosyası (5 saatlik + haftalık). Claude Code'un durum satırına
    /// tools\claude-statusline.ps1 bağlanınca her mesajda güncellenir.
    /// </summary>
    public string ClaudeUsageFile { get; set; } = "%USERPROFILE%\\.claude\\deckos-usage.json";

    /// <summary>Yenileme aralığı (saniye, en az 10).</summary>
    public int RefreshSeconds { get; set; } = 30;
}
