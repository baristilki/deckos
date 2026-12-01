# L-Connect 3'ü kapatır (Lian Li fanlarını PcCompanion yönetsin) ya da geri açar. Yönetici olarak çalıştırılmalı.
#   .\lconnect.ps1 kapat   → servisler devre dışı, uygulama kapalı, açılışta başlamaz
#   .\lconnect.ps1 ac      → eski haline (L-Connect yönetir; PcCompanion'da settings.json → lianli.enabled=false yapın)
# Kablosuz alıcı (WinUSB) aynı anda tek programa açılır: ikisi birlikte çalışamaz.
param([Parameter(Mandatory)][ValidateSet('ac', 'kapat')][string]$Islem)

$services = 'LConnectServiceWatcher', 'LConnectService'
$task = @{ Path = '\LianLi\'; Name = 'L-Connect 3' }

if ($Islem -eq 'kapat') {
    foreach ($s in $services) {
        if (Get-Service $s -ErrorAction SilentlyContinue) {
            Set-Service $s -StartupType Disabled
            Stop-Service $s -Force -ErrorAction SilentlyContinue
            "{0}: {1}, Disabled" -f $s, (Get-Service $s).Status
        }
    }
    Disable-ScheduledTask -TaskPath $task.Path -TaskName $task.Name -ErrorAction SilentlyContinue | Out-Null
    Get-Process 'L-Connect 3', 'L-Connect-Service', 'L-Connect-Service-Watcher' -ErrorAction SilentlyContinue | Stop-Process -Force
    "L-Connect kapatıldı."
} else {
    foreach ($s in 'LConnectService', 'LConnectServiceWatcher') {
        if (Get-Service $s -ErrorAction SilentlyContinue) {
            Set-Service $s -StartupType Automatic
            Start-Service $s -ErrorAction SilentlyContinue
            "{0}: {1}" -f $s, (Get-Service $s).Status
        }
    }
    Enable-ScheduledTask -TaskPath $task.Path -TaskName $task.Name -ErrorAction SilentlyContinue | Out-Null
    $exe = 'C:\Program Files\Lian-Li\L-Connect 3\L-Connect 3.exe'
    if (Test-Path $exe) { Start-Process $exe }
    "L-Connect açıldı. PcCompanion'ın alıcıyı bırakması için ayarlardan 'Lian Li kontrolü'nü kapatın."
}
