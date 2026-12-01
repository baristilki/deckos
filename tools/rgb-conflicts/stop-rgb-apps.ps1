# PcCompanion: OpenRGB ile çakışan RGB yazılımlarını durdurur ve otomatik başlamalarını kapatır.
# Yönetici olarak çalıştırılmalı. Önceki durum backup.json'a yazılır; geri almak için restore-rgb-apps.ps1.
$ErrorActionPreference = 'Continue'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$backupPath = Join-Path $dir 'backup.json'
$log = Join-Path $dir 'stop.log'
Start-Transcript -Path $log -Force | Out-Null

$services = 'LightKeeperService','Mystic_Light_Service','MSI_Center_Service','MSI_Case_Service',
            'LGHUBUpdaterService','logi_lamparray_service','LConnectService','LConnectServiceWatcher'
$processes = 'LEDKeeper2','LightKeeperService','Mystic_Light_Service','MSI.CentralServer','MSI.TerminalServer',
             'MSI_Case_Service','MSI_Central_Service','lghub_agent','lghub_system_tray','lghub_updater','lghub',
             'L-Connect 3','L-Connect-Service','L-Connect-Service-Watcher'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runNames = 'LGHUB'
$tasks = @(@{ Path = '\LianLi\'; Name = 'L-Connect 3' })

# Yedek (yalnızca ilk çalıştırmada — tekrar çalıştırınca "Disabled" durumunu yedeklemesin)
if (-not (Test-Path $backupPath)) {
    $b = [ordered]@{ services = @{}; run = @{}; tasks = @{} }
    foreach ($s in $services) { $svc = Get-Service $s -ErrorAction SilentlyContinue; if ($svc) { $b.services[$s] = "$($svc.StartType)" } }
    foreach ($n in $runNames) { $v = (Get-ItemProperty $runKey -Name $n -ErrorAction SilentlyContinue).$n; if ($v) { $b.run[$n] = $v } }
    foreach ($t in $tasks) { $st = Get-ScheduledTask -TaskPath $t.Path -TaskName $t.Name -ErrorAction SilentlyContinue; if ($st) { $b.tasks["$($t.Path)$($t.Name)"] = "$($st.State)" } }
    $b | ConvertTo-Json -Depth 4 | Set-Content -Path $backupPath -Encoding utf8
    "Yedek yazildi: $backupPath"
}

foreach ($s in $services) {
    if (Get-Service $s -ErrorAction SilentlyContinue) {
        Set-Service -Name $s -StartupType Disabled
        Stop-Service -Name $s -Force -ErrorAction SilentlyContinue
        "Servis: $s -> $((Get-Service $s).Status), Disabled"
    }
}
foreach ($p in $processes) { Get-Process -Name $p -ErrorAction SilentlyContinue | ForEach-Object { Stop-Process -Id $_.Id -Force; "Surec kapatildi: $p ($($_.Id))" } }
foreach ($n in $runNames) { if ((Get-ItemProperty $runKey -Name $n -ErrorAction SilentlyContinue).$n) { Remove-ItemProperty $runKey -Name $n; "Run kaldirildi: $n" } }
foreach ($t in $tasks) { Disable-ScheduledTask -TaskPath $t.Path -TaskName $t.Name -ErrorAction SilentlyContinue | Out-Null; "Gorev kapatildi: $($t.Path)$($t.Name)" }

Stop-Transcript | Out-Null
