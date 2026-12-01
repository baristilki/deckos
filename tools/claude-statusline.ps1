# DeckOS için Claude Code durum satırı (statusLine) betiği.
# Claude Code her güncellemede bu betiğe bir JSON gönderir; içindeki rate_limits (5 saatlik ve haftalık
# kullanım yüzdesi) %USERPROFILE%\.claude\deckos-usage.json dosyasına yazılır, DeckOS AI kartı oradan okur.
# Kimlik bilgisine (token) dokunulmaz. Ekrana kısa bir durum satırı da basar.
#
# Kurulum (~/.claude/settings.json):
#   "statusLine": { "type": "command", "refreshInterval": 60,
#     "command": "powershell -NoProfile -ExecutionPolicy Bypass -File \"C:\\...\\tools\\claude-statusline.ps1\"" }
$ErrorActionPreference = 'SilentlyContinue'
[Console]::InputEncoding = [Text.Encoding]::UTF8
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$raw = [Console]::In.ReadToEnd()
try { $data = $raw | ConvertFrom-Json } catch { $data = $null }

$line = 'Claude'
if ($data) {
    if ($data.model.display_name) { $line = $data.model.display_name }
    $limits = $data.rate_limits
    if ($limits) {
        $out = [ordered]@{
            at          = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
            session     = $data.session_id
            rate_limits = $limits
        }
        $target = Join-Path $env:USERPROFILE '.claude\deckos-usage.json'
        $temp = "$target.tmp"
        ($out | ConvertTo-Json -Depth 6 -Compress) | Set-Content -Path $temp -Encoding UTF8
        Move-Item -Path $temp -Destination $target -Force

        $parts = @()
        if ($null -ne $limits.five_hour.used_percentage) { $parts += ('5sa %{0:N0}' -f $limits.five_hour.used_percentage) }
        if ($null -ne $limits.seven_day.used_percentage) { $parts += ('hafta %{0:N0}' -f $limits.seven_day.used_percentage) }
        if ($parts.Count) { $line += ' · ' + ($parts -join ' · ') }
    }
}
Write-Output $line
