# Draws MinTorrent.ico (16-256 px, PNG-compressed entries). Re-run after changing the design:
#   powershell -ExecutionPolicy Bypass -File Assets\make-icon.ps1
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

function New-IconPng([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)

    # Rounded square with a blue gradient (Fluent accent tones).
    $inset = [Math]::Max(0.5, $size * 0.03)
    $rect = New-Object System.Drawing.RectangleF $inset, $inset, ($size - 2 * $inset), ($size - 2 * $inset)
    $r = $size * 0.22
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($rect.X, $rect.Y, 2 * $r, 2 * $r, 180, 90)
    $path.AddArc($rect.Right - 2 * $r, $rect.Y, 2 * $r, 2 * $r, 270, 90)
    $path.AddArc($rect.Right - 2 * $r, $rect.Bottom - 2 * $r, 2 * $r, 2 * $r, 0, 90)
    $path.AddArc($rect.X, $rect.Bottom - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $path.CloseFigure()
    $top = [System.Drawing.Color]::FromArgb(255, 71, 158, 245)
    $bottom = [System.Drawing.Color]::FromArgb(255, 0, 90, 190)
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, $top, $bottom, 90
    $g.FillPath($brush, $path)

    # White download arrow over a tray line.
    $white = [System.Drawing.Brushes]::White
    $cx = $size / 2.0
    $shaftW = $size * 0.15
    $shaftTop = $size * 0.20
    $headTop = $size * 0.42
    $headW = $size * 0.46
    $tip = $size * 0.66
    $g.FillRectangle($white, [float]($cx - $shaftW / 2), [float]$shaftTop, [float]$shaftW, [float]($headTop - $shaftTop + 1))
    $pts = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF ([float]($cx - $headW / 2)), ([float]$headTop)),
        (New-Object System.Drawing.PointF ([float]($cx + $headW / 2)), ([float]$headTop)),
        (New-Object System.Drawing.PointF ([float]$cx), ([float]$tip))
    )
    $g.FillPolygon($white, $pts)
    $trayH = [Math]::Max(1.0, $size * 0.075)
    $trayW = $size * 0.56
    $trayY = $size * 0.73
    $trayPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $tr = [Math]::Min($trayH / 2, $trayW / 2)
    $trayRect = New-Object System.Drawing.RectangleF ([float]($cx - $trayW / 2)), ([float]$trayY), ([float]$trayW), ([float]$trayH)
    if ($tr -ge 1) {
        $trayPath.AddArc($trayRect.X, $trayRect.Y, 2 * $tr, $trayH, 90, 180)
        $trayPath.AddArc($trayRect.Right - 2 * $tr, $trayRect.Y, 2 * $tr, $trayH, 270, 180)
        $trayPath.CloseFigure()
        $g.FillPath($white, $trayPath)
    } else {
        $g.FillRectangle($white, $trayRect)
    }

    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return , $ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = foreach ($s in $sizes) { , (New-IconPng $s) }

$out = Join-Path $PSScriptRoot 'MinTorrent.ico'
$fs = [System.IO.File]::Create($out)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $data = $images[$i]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([Byte]$dim); $w.Write([Byte]$dim); $w.Write([Byte]0); $w.Write([Byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$data.Length); $w.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($data in $images) { $w.Write($data) }
$w.Close()

# A preview PNG for the README / quick visual check.
[System.IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'MinTorrent-256.png'), $images[-1])
Write-Host "Wrote $out"
