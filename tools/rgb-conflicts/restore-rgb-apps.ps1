# PcCompanion: stop-rgb-apps.ps1'in yaptığını geri alır (backup.json'dan). Yönetici olarak çalıştırılmalı.
$ErrorActionPreference = 'Continue'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$backupPath = Join-Path $dir 'backup.json'
if (-not (Test-Path $backupPath)) { Write-Error "Yedek yok: $backupPath"; exit 1 }
$b = Get-Content $backupPath -Raw | ConvertFrom-Json
Start-Transcript -Path (Join-Path $dir 'restore.log') -Force | Out-Null

foreach ($p in $b.services.PSObject.Properties) {
    Set-Service -Name $p.Name -StartupType $p.Value
    if ($p.Value -ne 'Disabled' -and $p.Value -ne 'Manual') { Start-Service -Name $p.Name -ErrorAction SilentlyContinue }
    "Servis: $($p.Name) -> $($p.Value)"
}
foreach ($p in $b.run.PSObject.Properties) {
    Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name $p.Name -Value $p.Value
    "Run geri yazildi: $($p.Name)"
}
foreach ($p in $b.tasks.PSObject.Properties) {
    if ($p.Value -ne 'Disabled') {
        $i = $p.Name.LastIndexOf('\')
        Enable-ScheduledTask -TaskPath $p.Name.Substring(0, $i + 1) -TaskName $p.Name.Substring($i + 1) | Out-Null
        "Gorev acildi: $($p.Name)"
    }
}
Remove-Item $backupPath
Stop-Transcript | Out-Null
"Bitti. Uygulamalar (G HUB, MSI Center, L-Connect) bir sonraki oturum acilisinda kendiliginden baslar."
