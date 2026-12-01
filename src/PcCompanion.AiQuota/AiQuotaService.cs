using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PcCompanion.Core.Messaging;
using PcCompanion.Core.Settings;

namespace PcCompanion.AiQuota;

/// <summary>"ai" topic'i. Araç kurulu değilse ilgili alan null.</summary>
public sealed record AiQuotaSnapshot(ClaudeQuota? Claude, CodexQuota? Codex, long UpdatedAt);

/// <summary>Claude Code ve Codex kullanımını yerel kayıtlardan okur (API anahtarı, ağ isteği yok).</summary>
public sealed class AiQuotaService(IEventBus bus, ISettingsStore settings, ILogger<AiQuotaService> logger) : BackgroundService
{
    public const string Topic = "ai";

    private readonly ClaudeUsageScanner _claude = new();
    private readonly CodexUsageReader _codex = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // İlk tarama yüzlerce MB okuyabilir: host açılışını bekletmesin.
        await Task.Yield();
        var first = true;

        while (!stoppingToken.IsCancellationRequested)
        {
            var options = settings.Get<AiQuotaOptions>("ai");
            var sw = Stopwatch.StartNew();
            var now = DateTimeOffset.Now;

            ClaudeQuota? claude = null;
            CodexQuota? codex = null;
            try
            {
                var claudeDir = Environment.ExpandEnvironmentVariables(options.ClaudeDir);
                if (_claude.Exists(claudeDir))
                {
                    claude = await Task.Run(() => _claude.Scan(claudeDir, options.ClaudeBlockTokenLimit, now), stoppingToken);
                    var limitsFile = Environment.ExpandEnvironmentVariables(options.ClaudeUsageFile);
                    claude = claude with { Limits = ClaudeLimitsReader.Read(limitsFile, now) };
                }

                var codexDir = Environment.ExpandEnvironmentVariables(options.CodexDir);
                if (_codex.Exists(codexDir))
                {
                    codex = await Task.Run(() => _codex.Read(codexDir, now), stoppingToken);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "AI kullanım kayıtları okunamadı");
            }

            bus.PublishState(Topic, new AiQuotaSnapshot(claude, codex, now.ToUnixTimeMilliseconds()));
            if (first)
            {
                first = false;
                logger.LogInformation("AI kota: ilk tarama {Ms} ms (Claude {Claude}, Codex {Codex})",
                    sw.ElapsedMilliseconds, claude is null ? "yok" : $"{claude.Messages} mesaj/5sa", codex?.Plan ?? "yok");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(10, options.RefreshSeconds)), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
