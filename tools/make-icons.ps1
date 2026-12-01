# DeckOS uygulama ikonlarını (PNG) web/brand altına üretir. web/brand/deckos.svg ile aynı çizim.
# iOS ana ekran ikonu köşesiz kare olmalı (iOS kendisi yuvarlar); Android/favicon için de aynı kare kullanılır.
# Çalıştırma: powershell -ExecutionPolicy Bypass -File tools\make-icons.ps1
Add-Type -AssemblyName System.Drawing
$out = Join-Path (Split-Path -Parent $PSScriptRoot) 'web\brand'
New-Item -ItemType Directory -Force $out | Out-Null

function New-RoundRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    $p
}

function Draw-Icon([int]$size, [string]$file, [bool]$rounded) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $k = $size / 512.0

    $bgRect = New-Object System.Drawing.RectangleF 0, 0, $size, $size
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush $bgRect, ([System.Drawing.Color]::FromArgb(255, 0x12, 0x1a, 0x2b)), ([System.Drawing.Color]::FromArgb(255, 7, 10, 16)), 90
    $shape = if ($rounded) { New-RoundRect 0 0 $size $size (112 * $k) } else { $null }
    if ($shape) { $g.FillPath($bg, $shape) } else { $g.FillRectangle($bg, $bgRect) }

    # Sol üstte mavi parıltı
    $glowPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $glowPath.AddEllipse([single](-90 * $k), [single](-90 * $k), [single](520 * $k), [single](520 * $k))
    $glow = New-Object System.Drawing.Drawing2D.PathGradientBrush $glowPath
    $glow.CenterColor = [System.Drawing.Color]::FromArgb(90, 0x4f, 0x8c, 0xff)
    $glow.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 0x4f, 0x8c, 0xff))
    if ($shape) { $g.SetClip($shape) }
    $g.FillPath($glow, $glowPath)
    $g.ResetClip()

    $keyRect = New-Object System.Drawing.RectangleF ([single](92 * $k)), ([single](92 * $k)), ([single](150 * $k)), ([single](150 * $k))
    $accent = New-Object System.Drawing.Drawing2D.LinearGradientBrush $keyRect, ([System.Drawing.Color]::FromArgb(255, 0x4f, 0x8c, 0xff)), ([System.Drawing.Color]::FromArgb(255, 0xa7, 0x8b, 0xfa)), 45
    $dark = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0x1d, 0x26, 0x38))
    $edge = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(20, 255, 255, 255)), ([single](3 * $k))

    foreach ($pos in @(@(92, 92, $true), @(270, 92, $false), @(92, 270, $false), @(270, 270, $false))) {
        $p = New-RoundRect ([single]($pos[0] * $k)) ([single]($pos[1] * $k)) ([single](150 * $k)) ([single](150 * $k)) ([single](36 * $k))
        if ($pos[2]) { $g.FillPath($accent, $p) } else { $g.FillPath($dark, $p); $g.DrawPath($edge, $p) }
    }

    $dot = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0x4f, 0x8c, 0xff))
    $g.FillEllipse($dot, [single](329 * $k), [single](329 * $k), [single](32 * $k), [single](32 * $k))

    $bmp.Save((Join-Path $out $file), [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    "  $file"
}

"İkonlar: $out"
foreach ($s in 76, 120, 152, 167, 180) { Draw-Icon $s "apple-touch-icon-$s.png" $false }
# Eski iOS, link etiketini okuyamazsa sitenin kökünde bu adları arar.
Draw-Icon 152 '..\apple-touch-icon.png' $false
Draw-Icon 152 '..\apple-touch-icon-precomposed.png' $false
Draw-Icon 192 'icon-192.png' $false
Draw-Icon 512 'icon-512.png' $false
Draw-Icon 32 'favicon-32.png' $true
