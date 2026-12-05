using System.Diagnostics;
using System.Text;
using DeckOS.Core.Settings;

namespace DeckOS.Server.Desktop;

/// <summary>config/settings.json → "network".</summary>
public sealed class NetworkOptions
{
    /// <summary>Açılışta Windows Güvenlik Duvarı'na izin kuralını ekle/onar.</summary>
    public bool Firewall { get; set; } = true;

    /// <summary>Yerel ağdaki ad: tablette http://deckos.local açılır. Boşsa ad yayınlanmaz.</summary>
    public string Name { get; set; } = "deckos";
}

/// <summary>
/// Açılışta güvenlik duvarı iznini denetler, eksikse ekler: tablet/telefon kullanıcı hiçbir şey yapmadan bağlanabilsin.
/// Kural yalnız aynı yerel ağdaki cihazlara (LocalSubnet) açıktır, ama her ağ türünde (Özel/Ortak/Etki alanı) geçerlidir:
/// Windows ev Wi-Fi'sini çoğu zaman "Ortak" sayar. Windows'un "Erişime izin ver" penceresi iptal edilince oluşturduğu
/// engelleme kuralları da silinir (engelleme izinden üstündür).
/// </summary>
public sealed class FirewallSetup(ServerInfo info, ISettingsStore settings, ILogger<FirewallSetup> logger) : BackgroundService
{
    /// <summary>Kurulumun eklediği/kaldırırken sildiği kuralla aynı ad. Kaynaktan çalışırken ayrı ad: ikisi birbirini silmesin.</summary>
    private static string RuleName => UpdateService.Installed() ? "DeckOS" : "DeckOS (kaynak)";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Get<NetworkOptions>("network").Firewall)
        {
            return;
        }

        if (!info.Elevated)
        {
            logger.LogInformation("Yönetici değil: güvenlik duvarı izni denetlenmedi");
            return;
        }

        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            return;
        }

        try
        {
            var result = await RunAsync(Script(exe), stoppingToken);
            switch (result)
            {
                case "ok":
                    logger.LogDebug("Güvenlik duvarı izni yerinde");
                    break;
                case { } r when r.StartsWith("fixed", StringComparison.Ordinal):
                    logger.LogInformation("Güvenlik duvarı izni eklendi (yerel ağ, tüm ağ türleri){Blocks}",
                        r.Length > 6 ? $"; {r[6..]} engelleme kuralı silindi" : "");
                    break;
                default:
                    logger.LogWarning("Güvenlik duvarı izni denetlenemedi: {Result}", result);
                    break;
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            logger.LogWarning("Güvenlik duvarı izni denetlenemedi: {Message}", ex.Message);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// NetSecurity cmdlet'leri: çıktıları Windows diline göre değişmez (netsh'in değişir).
    /// Programa ait gelen kuralları bulur; doğru tek kural varsa dokunmaz, yoksa hepsini silip yenisini ekler.
    /// </summary>
    private static string Script(string exe)
    {
        var path = exe.Replace("'", "''");
        return $$"""
            $ErrorActionPreference = 'Stop'
            $exe = '{{path}}'
            $name = '{{RuleName}}'
            $mine = @(Get-NetFirewallApplicationFilter -Program $exe -ErrorAction SilentlyContinue |
                Get-NetFirewallRule -ErrorAction SilentlyContinue | Where-Object { $_.Direction -eq 'Inbound' })
            $named = @(Get-NetFirewallRule -DisplayName $name -ErrorAction SilentlyContinue)
            $blocks = @($mine | Where-Object { $_.Action -eq 'Block' })
            $good = @($named | Where-Object {
                $_.Direction -eq 'Inbound' -and $_.Action -eq 'Allow' -and $_.Enabled -eq 'True' -and $_.Profile -eq 'Any' -and
                ($_ | Get-NetFirewallApplicationFilter).Program -eq $exe -and
                @(($_ | Get-NetFirewallAddressFilter).RemoteAddress) -contains 'LocalSubnet' })
            if ($blocks.Count -eq 0 -and $good.Count -eq 1 -and $named.Count -eq 1) { 'ok'; exit }
            $blocks | Remove-NetFirewallRule
            $named | Remove-NetFirewallRule
            New-NetFirewallRule -DisplayName $name -Direction Inbound -Action Allow -Program $exe -Profile Any `
                -RemoteAddress LocalSubnet -Description 'DeckOS paneli: yerel agdaki tablet ve telefonlar' | Out-Null
            if ($blocks.Count -gt 0) { "fixed:$($blocks.Count)" } else { 'fixed' }
            """;
    }

    private static async Task<string> RunAsync(string script, CancellationToken ct)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        }) ?? throw new InvalidOperationException("powershell başlatılamadı");
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            process.Kill();
            return "zaman aşımı";
        }

        var text = (await output).Trim();
        return text.Length > 0 ? text.Split('\n')[^1].Trim() : (await error).Trim() is { Length: > 0 } e ? e.Split('\n')[0].Trim() : "boş çıktı";
    }
}
