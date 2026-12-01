# OpenRGB'nin taşınabilir sürümünü tools\openrgb'ye indirir (geliştirme ve kurulum paketi için).
# Resmi GitHub sürümü; SHA-256 özeti doğrulanmadan açılmaz.
$ErrorActionPreference = 'Stop'

$version = '1.1'
$file = 'OpenRGB_1.1_Windows_64_8e16de2.zip'
$sha256 = '63291726c6fc84eb479ef2ee752e97e1187f6ce9c49fd27eee40ded588a8172a'
$url = "https://github.com/CalcProgrammer1/OpenRGB/releases/download/release_$version/$file"

$root = Split-Path $PSScriptRoot
$target = Join-Path $root 'tools\openrgb'
if (Get-ChildItem $target -Recurse -Filter OpenRGB.exe -ErrorAction SilentlyContinue) {
    Write-Host "OpenRGB zaten var: $target" -ForegroundColor Green
    return
}

New-Item -ItemType Directory -Force $target | Out-Null
$zip = Join-Path (Join-Path $root 'tools') $file
Write-Host "İndiriliyor: $url"
Invoke-WebRequest $url -OutFile $zip -UseBasicParsing

$actual = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actual -ne $sha256) {
    Remove-Item $zip
    throw "SHA-256 uyuşmuyor ($actual). Dosya silindi."
}

Expand-Archive $zip -DestinationPath $target -Force
Remove-Item $zip
Write-Host "OpenRGB $version hazır: $target" -ForegroundColor Green
