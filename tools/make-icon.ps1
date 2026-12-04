# Regenerates assets/app.ico (a padlock) at 16/20/24/32/40/48/64/256 px.
# Usage: powershell -NoProfile -File tools/make-icon.ps1
Add-Type -AssemblyName System.Drawing
$out = Join-Path (Split-Path -Parent $PSScriptRoot) 'assets\app.ico'

function New-LockPng([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)

    # Shackle
    $penW = [Math]::Max(1.5, $s * 0.11)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 70, 80, 95)), $penW
    $sx = $s * 0.28; $sw = $s * 0.44
    $g.DrawArc($pen, $sx, $s * 0.08, $sw, $s * 0.50, 180, 180)
    $g.DrawLine($pen, $sx, $s * 0.33, $sx, $s * 0.48)
    $g.DrawLine($pen, $sx + $sw, $s * 0.33, $sx + $sw, $s * 0.48)

    # Body
    $bx = $s * 0.14; $by = $s * 0.44; $bw = $s * 0.72; $bh = $s * 0.50
    $r = [Math]::Max(2, $s * 0.12)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($bx, $by, $r, $r, 180, 90)
    $path.AddArc($bx + $bw - $r, $by, $r, $r, 270, 90)
    $path.AddArc($bx + $bw - $r, $by + $bh - $r, $r, $r, 0, 90)
    $path.AddArc($bx, $by + $bh - $r, $r, $r, 90, 90)
    $path.CloseFigure()
    $rect = New-Object System.Drawing.RectangleF $bx, $by, $bw, $bh
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect,
        ([System.Drawing.Color]::FromArgb(255, 32, 150, 120)),
        ([System.Drawing.Color]::FromArgb(255, 16, 105, 85)), 90
    $g.FillPath($brush, $path)

    # Keyhole
    $white = [System.Drawing.Brushes]::White
    $kh = $s * 0.13
    $g.FillEllipse($white, $s * 0.5 - $kh / 2, $by + $bh * 0.22, $kh, $kh)
    $g.FillRectangle($white, $s * 0.5 - $kh * 0.22, $by + $bh * 0.22 + $kh * 0.6, $kh * 0.44, $bh * 0.38)

    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    if ($s -ge 256) {
        # Large frame: PNG (what the Windows shell expects at 256 px).
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    } else {
        # Small frames: classic 32-bit DIB so System.Drawing.Icon can load them
        # (it is used for the tray icon and cannot decode PNG frames).
        $bw = New-Object System.IO.BinaryWriter $ms
        $bw.Write([UInt32]40); $bw.Write([Int32]$s); $bw.Write([Int32]($s * 2))
        $bw.Write([UInt16]1); $bw.Write([UInt16]32); $bw.Write([UInt32]0)
        $bw.Write([UInt32]0); $bw.Write([Int32]0); $bw.Write([Int32]0)
        $bw.Write([UInt32]0); $bw.Write([UInt32]0)
        for ($y = $s - 1; $y -ge 0; $y--) {
            for ($x = 0; $x -lt $s; $x++) {
                $c = $bmp.GetPixel($x, $y)
                $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A)
            }
        }
        # AND mask: all zero (alpha channel carries transparency), rows padded to 4 bytes.
        $maskRow = [int]([Math]::Ceiling($s / 32.0) * 4)
        $bw.Write((New-Object byte[] ($maskRow * $s)))
        $bw.Flush()
    }
    $bmp.Dispose()
    return ,$ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$pngs = foreach ($s in $sizes) { ,(New-LockPng $s) }

$fs = [System.IO.File]::Create($out)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $len = $pngs[$i].Length
    $w.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $w.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$len); $w.Write([UInt32]$offset)
    $offset += $len
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
"wrote $out"
