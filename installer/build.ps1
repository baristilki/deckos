# PcCompanion kurulum paketini üretir: artifacts\installer\PcCompanion-Setup-<sürüm>.exe
#
#   1. Sunucuyu tek dosya, kendi içinde .NET ile yayınlar (hedef PC'de .NET kurulu olması gerekmez)
#   2. web\ istemcisini yanına kopyalar
#   3. Inno Setup ile Setup.exe derler
#
# Gereken: .NET 10 SDK, Inno Setup 6 (winget install JRSoftware.InnoSetup --scope user)
$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot
$publish = Join-Path $root 'artifacts\publish'
$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
Write-Host "PcCompanion $version" -ForegroundColor Cyan

if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }

Write-Host '1/3 Yayınlanıyor...'
# OutputType=WinExe: kurulu sürüm konsol penceresi açmaz (loglar %ProgramData%\PcCompanion\logs).
dotnet publish (Join-Path $root 'src\PcCompanion.Server') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:PcCompanionWindowless=true -p:DebugType=none -o $publish --nologo
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish başarısız' }

Write-Host '2/3 Web istemcisi ve OpenRGB kopyalanıyor...'
Copy-Item (Join-Path $root 'web') (Join-Path $publish 'web') -Recurse

# OpenRGB (RGB kontrolü): tools\openrgb'deki taşınabilir sürüm, lisans ve kaynak bilgisiyle birlikte.
$openRgb = Join-Path $root 'tools\openrgb'
if (Test-Path $openRgb) {
    Copy-Item $openRgb (Join-Path $publish 'openrgb') -Recurse
    Copy-Item (Join-Path $PSScriptRoot 'third-party\OpenRGB-*.txt') (Join-Path $publish 'openrgb')
} else {
    Write-Warning 'tools\openrgb yok: kurulum RGB kontrolü olmadan hazırlanacak (README: OpenRGB indirme).'
}
# Kurulu sürümde gereksiz: IIS dosyası ve geliştirme ayarları.
'web.config', 'appsettings.Development.json', 'PcCompanion.Server.staticwebassets.endpoints.json' |
    ForEach-Object { Join-Path $publish $_ } | Where-Object { Test-Path $_ } | Remove-Item
Get-ChildItem $publish -Filter '*.xml' | Remove-Item

Write-Host '3/3 Setup.exe derleniyor...'
$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup bulunamadı: winget install JRSoftware.InnoSetup --scope user' }

& $iscc "/DAppVersion=$version" (Join-Path $PSScriptRoot 'PcCompanion.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup derlemesi başarısız' }

$setup = Get-ChildItem (Join-Path $root 'artifacts\installer') -Filter '*.exe' | Sort-Object LastWriteTime | Select-Object -Last 1
Write-Host "Hazır: $($setup.FullName) ($([math]::Round($setup.Length / 1MB, 1)) MB)" -ForegroundColor Green
