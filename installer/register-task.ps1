# PcCompanion'ı oturum açılınca YÖNETİCİ olarak, UAC sorusu olmadan başlatan zamanlanmış görev.
# Kurulum (yönetici) çalıştırır. PawnIO sürücüsüne erişim yönetici yetkisi ister.
param(
    [Parameter(Mandatory = $true)][string]$ExePath
)

$ErrorActionPreference = 'Stop'

# Konsoldaki oturum kullanıcısı: kurulum başka bir yönetici hesabıyla yükseltilmiş olsa bile
# görev, paneli kullanan kişinin oturumunda çalışsın.
$user = (Get-CimInstance Win32_ComputerSystem).UserName
if (-not $user) { $user = "$env:USERDOMAIN\$env:USERNAME" }

$action = New-ScheduledTaskAction -Execute $ExePath -WorkingDirectory (Split-Path $ExePath)
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest
# Süre sınırı yok (varsayılan 3 gün sonra durdururdu), pilde de çalışsın, ikinci kopya açılmasın.
$settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) `
    -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -MultipleInstances IgnoreNew

Register-ScheduledTask -TaskName 'PcCompanion' -Action $action -Trigger $trigger -Principal $principal `
    -Settings $settings -Description 'PcCompanion sunucusu (tablet paneli)' -Force | Out-Null
