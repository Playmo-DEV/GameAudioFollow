# Dessine le logo de GameAudioFollow (manette + ondes sonores sur fond dégradé violet -> bleu)
# avec System.Drawing, sans compiler d'exécutable.
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\make-icon.ps1
# Produit res\app.ico (16 à 256 px), res\logo-256.png et res\logo-preview.png.
param([string]$OutDir = (Join-Path $PSScriptRoot '..\res'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$Top    = [Drawing.Color]::FromArgb(139, 92, 246)
$Bottom = [Drawing.Color]::FromArgb(37, 99, 235)

function New-RoundedRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $d = 2 * $r
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

# Dessin sur une grille de 256 unités, mis à l'échelle ; les petites tailles sont simplifiées.
function New-Logo([int]$size) {
    $bmp = New-Object Drawing.Bitmap($size, $size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.ScaleTransform($size / 256.0, $size / 256.0)
    $tiny = $size -le 20
    $small = $size -le 32

    $inset = if ($small) { 0 } else { 8 }
    $gradient = New-Object Drawing.Drawing2D.LinearGradientBrush(
        (New-Object Drawing.PointF(0, 0)), (New-Object Drawing.PointF(256, 256)), $Top, $Bottom)
    $radius = if ($small) { 52 } else { 56 }
    $g.FillPath($gradient, (New-RoundedRect $inset $inset (256 - 2 * $inset) (256 - 2 * $inset) $radius))

    # Manette blanche
    $dy = -6
    $white = [Drawing.Brushes]::White
    $g.FillPath($white, (New-RoundedRect 34 (116 + $dy) 188 72 36))
    $g.FillEllipse($white, 40, 150 + $dy, 76, 80)
    $g.FillEllipse($white, 140, 150 + $dy, 76, 80)

    # Croix directionnelle et boutons "découpés" dans le dégradé
    if (-not $tiny) {
        $g.FillPath($gradient, (New-RoundedRect 75 (128 + $dy) 18 46 4))
        $g.FillPath($gradient, (New-RoundedRect 61 (142 + $dy) 46 18 4))
        $g.FillEllipse($gradient, 160, 128 + $dy, 22, 22)
        $g.FillEllipse($gradient, 182, 150 + $dy, 22, 22)
    }

    # Ondes sonores
    $penWidth = if ($small) { 20 } else { 15 }
    $pen = New-Object Drawing.Pen([Drawing.Color]::White, $penWidth)
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $cx = 128; $cy = 106 + $dy
    $r1 = if ($small) { 36 } else { 30 }
    $g.DrawArc($pen, $cx - $r1, $cy - $r1, 2 * $r1, 2 * $r1, 228, 84)
    if (-not $small) {
        $r2 = 60
        $g.DrawArc($pen, $cx - $r2, $cy - $r2, 2 * $r2, 2 * $r2, 234, 72)
    }

    $pen.Dispose(); $gradient.Dispose(); $g.Dispose()
    return $bmp
}

function Get-PngBytes([Drawing.Bitmap]$bmp) {
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    return , $ms.ToArray()
}

# Image d'icône 32 bits non compressée (DIB) : en-tête BITMAPINFO, pixels BGRA de bas en haut, masque AND vide.
function Get-DibBytes([Drawing.Bitmap]$bmp) {
    $s = $bmp.Width
    $maskStride = [int]([Math]::Floor(($s + 31) / 32)) * 4
    $ms = New-Object IO.MemoryStream
    $w = New-Object IO.BinaryWriter($ms)
    $w.Write([int]40); $w.Write([int]$s); $w.Write([int]($s * 2))
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([int]0); $w.Write([int]($s * $s * 4 + $maskStride * $s))
    $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0)
    for ($y = $s - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $s; $x++) {
            $c = $bmp.GetPixel($x, $y)
            $w.Write([byte]$c.B); $w.Write([byte]$c.G); $w.Write([byte]$c.R); $w.Write([byte]$c.A)
        }
    }
    $w.Write((New-Object byte[] ($maskStride * $s)))
    $w.Flush()
    return , $ms.ToArray()
}

New-Item -ItemType Directory -Force $OutDir | Out-Null
$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$frames = @(); $blobs = @()
foreach ($s in $sizes) {
    $b = New-Logo $s
    $frames += $b
    if ($s -ge 256) { $blobs += , (Get-PngBytes $b) } else { $blobs += , (Get-DibBytes $b) }
}

$ico = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter($ico)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([int]$blobs[$i].Length); $w.Write([int]$offset)
    $offset += $blobs[$i].Length
}
foreach ($b in $blobs) { $w.Write([byte[]]$b) }
$w.Flush()
[IO.File]::WriteAllBytes((Join-Path $OutDir 'app.ico'), $ico.ToArray())
$frames[-1].Save((Join-Path $OutDir 'logo-256.png'), [Drawing.Imaging.ImageFormat]::Png)

# Planche d'aperçu : fond clair et fond sombre, plus le 16 px agrandi x4.
$preview = New-Object Drawing.Bitmap(760, 640)
$g = [Drawing.Graphics]::FromImage($preview)
$g.InterpolationMode = 'NearestNeighbor'
$g.FillRectangle([Drawing.Brushes]::White, 0, 0, 760, 320)
$g.FillRectangle((New-Object Drawing.SolidBrush([Drawing.Color]::FromArgb(32, 32, 32))), 0, 320, 760, 320)
foreach ($row in 0, 1) {
    $x = 20; $baseY = $row * 320 + 32
    foreach ($s in 256, 64, 48, 32, 24, 16) {
        $b = New-Logo $s
        $g.DrawImage($b, $x, $baseY + (256 - $s) / 2, $s, $s)
        $x += $s + 24
    }
    $g.DrawImage((New-Logo 16), $x, $baseY + 64, 64, 64)
}
$g.Dispose()
$preview.Save((Join-Path $OutDir 'logo-preview.png'), [Drawing.Imaging.ImageFormat]::Png)
Write-Host "Logo généré dans $OutDir"
