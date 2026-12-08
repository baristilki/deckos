using System.Diagnostics;
using DeckOS.Core.Messaging;

namespace DeckOS.Server.Layout;

/// <summary>
/// "autopage" topic'i: düzende bir sayfaya bağlanan program (ör. League of Legends) çalışıyorsa o sayfanın kimliği.
/// Tablet bu sayfaya kendiliğinden geçer, program kapanınca önceki sayfaya döner.
/// 2 saniyede bir, yalnız kural varsa ve bir cihaz dinliyorsa bakılır.
/// </summary>
public sealed class AutoPageService(IEventBus bus, LayoutService layout, ITopicWatchers watchers, ILogger<AutoPageService> logger) : BackgroundService
{
    public const string Topic = "autopage";

    private string? _last = "";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        do
        {
            try
            {
                Check();
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Otomatik sayfa denetlenemedi");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private void Check()
    {
        var rules = layout.AutoPages;
        string? page = null;
        string? app = null;
        if (rules.Count > 0)
        {
            if (!watchers.HasSubscriber(Topic))
            {
                return;
            }

            var running = RunningNames();
            foreach (var (pageId, apps) in rules)
            {
                app = apps.FirstOrDefault(running.Contains);
                if (app is not null)
                {
                    page = pageId;
                    break;
                }
            }
        }

        var key = page + "|" + app;
        if (key == _last)
        {
            return;
        }

        _last = key;
        if (page is not null)
        {
            logger.LogInformation("Otomatik sayfa: {App} çalışıyor → {Page}", app, page);
        }

        bus.PublishState(Topic, new { page, app });
    }

    private static HashSet<string> RunningNames()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                names.Add(process.ProcessName.ToLowerInvariant());
            }
        }

        return names;
    }
}
