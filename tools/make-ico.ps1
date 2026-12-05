# DeckOS .ico dosyalarını üretir (src\DeckOS.Server altına):
#   deckos.ico — exe ve kurulum simgesi (web/brand/deckos.svg ile aynı çizim, köşeleri yuvarlak)
#   tray.ico   — saatin yanındaki simge: arka plansız 2x2 tuş; 16 px'te de koyu/açık görev çubuğunda okunur
# Çalıştırma: powershell -ExecutionPolicy Bypass -File tools\make-ico.ps1
Add-Type -AssemblyName System.Drawing
$out = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\DeckOS.Server'

function New-RoundRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = [Math]::Max([single]0.5, $r * 2)
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    $p
}

function Color($a, $hex) {
    [System.Drawing.Color]::FromArgb($a, [Convert]::ToInt32($hex.Substring(0, 2), 16), [Convert]::ToInt32($hex.Substring(2, 2), 16), [Convert]::ToInt32($hex.Substring(4, 2), 16))
}

# Uygulama simgesi: koyu yuvarlak kare, sol üst tuş vurgulu.
function Draw-App([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $k = $size / 512.0
    $shape = New-RoundRect 0 0 $size $size (112 * $k)
    $rect = New-Object System.Drawing.RectangleF 0, 0, $size, $size
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, (Color 255 '121a2b'), (Color 255 '070a10'), 90
    $g.FillPath($bg, $shape)
    $keyRect = New-Object System.Drawing.RectangleF ([single](92 * $k)), ([single](92 * $k)), ([single](150 * $k)), ([single](150 * $k))
    $accent = New-Object System.Drawing.Drawing2D.LinearGradientBrush $keyRect, (Color 255 '4f8cff'), (Color 255 'a78bfa'), 45
    # Küçük boyutta koyu tuşlar arka plana karışmasın: biraz daha açık.
    $dark = New-Object System.Drawing.SolidBrush (Color 255 $(if ($size -le 32) { '2e3a52' } else { '1d2638' }))
    foreach ($pos in @(@(92, 92, $true), @(270, 92, $false), @(92, 270, $false), @(270, 270, $false))) {
        $p = New-RoundRect ([single]($pos[0] * $k)) ([single]($pos[1] * $k)) ([single](150 * $k)) ([single](150 * $k)) ([single](36 * $k))
        if ($pos[2]) { $g.FillPath($accent, $p) } else { $g.FillPath($dark, $p) }
    }
    $dot = New-Object System.Drawing.SolidBrush (Color 255 '4f8cff')
    $g.FillEllipse($dot, [single](329 * $k), [single](329 * $k), [single](32 * $k), [single](32 * $k))
    $g.Dispose()
    $bmp
}

# Tepsi simgesi: arka plansız dört tuş; vurgu tuşu mavi-mor, diğerleri yarı saydam açık gri.
function Draw-Tray([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $gap = [Math]::Max(1, [Math]::Round($size / 9))
    $pad = [Math]::Floor($size / 16)
    $cell = ($size - 2 * $pad - $gap) / 2.0
    $r = $cell * 0.26
    $keyRect = New-Object System.Drawing.RectangleF ([single]$pad), ([single]$pad), ([single]$cell), ([single]$cell)
    $accent = New-Object System.Drawing.Drawing2D.LinearGradientBrush $keyRect, (Color 255 '5b95ff'), (Color 255 'b197fc'), 45
    $soft = New-Object System.Drawing.SolidBrush (Color 255 '8b97ad')
    foreach ($pos in @(@(0, 0), @(1, 0), @(0, 1), @(1, 1))) {
        $x = $pad + $pos[0] * ($cell + $gap)
        $y = $pad + $pos[1] * ($cell + $gap)
        $p = New-RoundRect ([single]$x) ([single]$y) ([single]$cell) ([single]$cell) ([single]$r)
        if ($pos[0] -eq 0 -and $pos[1] -eq 0) { $g.FillPath($accent, $p) } else { $g.FillPath($soft, $p) }
    }
    $g.Dispose()
    $bmp
}

function Write-Ico([string]$file, [scriptblock]$draw, [int[]]$sizes) {
    # 256 px PNG; küçükler klasik 32 bit DIB (bazı okuyucular küçük PNG girdilerini açamıyor).
    $images = foreach ($s in $sizes) {
        $bmp = & $draw $s
        $ms = New-Object System.IO.MemoryStream
        if ($s -ge 256) {
            $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        } else {
            $bw = New-Object System.IO.BinaryWriter $ms
            $bw.Write([uint32]40); $bw.Write([int32]$s); $bw.Write([int32]($s * 2))
            $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]0)
            $maskRow = [Math]::Ceiling($s / 32) * 4
            $bw.Write([uint32]($s * $s * 4 + $maskRow * $s))
            $bw.Write([int32]0); $bw.Write([int32]0); $bw.Write([uint32]0); $bw.Write([uint32]0)
            for ($y = $s - 1; $y -ge 0; $y--) {
                for ($x = 0; $x -lt $s; $x++) {
                    $c = $bmp.GetPixel($x, $y)
                    $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A)
                }
            }
            $bw.Write((New-Object byte[] ($maskRow * $s)))
            $bw.Flush()
        }
        $bmp.Dispose()
        , $ms.ToArray()
    }
    $fs = [System.IO.File]::Create($file)
    $w = New-Object System.IO.BinaryWriter $fs
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $s = $sizes[$i]
        $w.Write([byte]($s % 256)); $w.Write([byte]($s % 256)); $w.Write([byte]0); $w.Write([byte]0)
        $w.Write([uint16]1); $w.Write([uint16]32)
        $w.Write([uint32]$images[$i].Length); $w.Write([uint32]$offset)
        $offset += $images[$i].Length
    }
    foreach ($img in $images) { $w.Write($img) }
    $w.Dispose()
    "  $file"
}

Write-Ico (Join-Path $out 'deckos.ico') ${function:Draw-App} @(16, 24, 32, 48, 64, 128, 256)
Write-Ico (Join-Path $out 'tray.ico') ${function:Draw-Tray} @(16, 20, 24, 32, 40, 48, 64)
