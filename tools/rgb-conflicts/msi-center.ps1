# MSI Center'ı güncelleme vb. için geçici olarak açar ya da yeniden kapatır. Yönetici olarak çalıştırılmalı.
#   .\msi-center.ps1 ac      → MSI Center servisleri açılır (ışık servisleri KAPALI kalır)
#   .\msi-center.ps1 kapat   → yeniden kapatılır
# Işık servisleri (Mystic_Light_Service, LightKeeperService) hiç açılmaz: açılırsa ışıkları ezer.
# MSI Center açıkken bile PcCompanion, LEDKeeper2'yi kapatmaya devam eder (ayar: rgb.stopConflictingApps).
param([Parameter(Mandatory)][ValidateSet('ac', 'kapat')][string]$Islem)

$services = 'MSI_Center_Service', 'MSI_Case_Service'
foreach ($s in $services) {
    if (-not (Get-Service $s -ErrorAction SilentlyContinue)) { continue }
    if ($Islem -eq 'ac') {
        Set-Service $s -StartupType Manual
        Start-Service $s -ErrorAction SilentlyContinue
    } else {
        Stop-Service $s -Force -ErrorAction SilentlyContinue
        Set-Service $s -StartupType Disabled
    }
    "{0}: {1}" -f $s, (Get-Service $s).Status
}

if ($Islem -eq 'ac') {
    # MSI Center bir Microsoft Store uygulaması: paket adıyla açılır.
    $pkg = Get-AppxPackage *MSICenter* -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($pkg) { Start-Process "shell:AppsFolder\$($pkg.PackageFamilyName)!App"; "MSI Center açılıyor. İşin bitince: .\msi-center.ps1 kapat" }
    else { "MSI Center'ı Başlat menüsünden aç. İşin bitince: .\msi-center.ps1 kapat" }
} else {
    Get-Process 'MSI Center', 'MSI.CentralServer', 'MSI.TerminalServer' -ErrorAction SilentlyContinue | Stop-Process -Force
    "MSI Center kapatıldı."
}
