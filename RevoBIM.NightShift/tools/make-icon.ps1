# Draws the RevoBIM Night Shift icon: the app's nightshift.ico (16 to 256 px) and the ribbon's
# RevoBIM.Revit\Resources\NightShift\icon.png (96 px, also the app's header). Run it after changing the drawing.
#
# The RevoBIM tile and palette: an orange crescent moon, with a green "run" arrow and the blue line of a schedule.
# NOTE: keep this file ASCII. Windows PowerShell 5.1 reads BOM-less UTF-8 as ANSI.
param([string]$Preview)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$icoPath = Join-Path $root 'RevoBIM.NightShift\nightshift.ico'
$pngPath = Join-Path (Split-Path -Parent $root) 'RevoBIM.Revit\Resources\NightShift\icon.png'

function C([string]$hex) { [System.Drawing.ColorTranslator]::FromHtml($hex) }

function Rounded([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = [Math]::Min($r * 2, [Math]::Min($w, $h))
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    $p
}

function New-Frame([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $u = $s / 109.0
    $tile = New-Object System.Drawing.SolidBrush (C '#1C1C1F')
    $orange = New-Object System.Drawing.SolidBrush (C '#E8912D')
    $green = New-Object System.Drawing.SolidBrush (C '#3FA75A')
    $blue = New-Object System.Drawing.SolidBrush (C '#4FA3E3')
    $g.FillPath($tile, (Rounded 0 0 $s $s (24 * $u)))

    # The moon: a disc with another taken out of it.
    $disc = New-Object System.Drawing.Drawing2D.GraphicsPath
    $disc.AddEllipse([float](17 * $u), [float](14 * $u), [float](62 * $u), [float](62 * $u))
    $bite = New-Object System.Drawing.Drawing2D.GraphicsPath
    $bite.AddEllipse([float](40 * $u), [float](6 * $u), [float](54 * $u), [float](54 * $u))
    $g.SetClip($bite, [System.Drawing.Drawing2D.CombineMode]::Exclude)
    $g.FillPath($orange, $disc)
    $g.ResetClip()

    # The arrow, on a ring of the tile's colour so it stands clear of the moon.
    $points = @(
        (New-Object System.Drawing.PointF ([float](58 * $u)), ([float](45 * $u))),
        (New-Object System.Drawing.PointF ([float](92 * $u)), ([float](64 * $u))),
        (New-Object System.Drawing.PointF ([float](58 * $u)), ([float](83 * $u))))
    $clear = New-Object System.Drawing.Pen (C '#1C1C1F'), ([float](11 * $u))
    $clear.LineJoin = 'Round'
    $g.DrawPolygon($clear, [System.Drawing.PointF[]]$points)
    $edge = New-Object System.Drawing.Pen (C '#3FA75A'), ([float](5 * $u))
    $edge.LineJoin = 'Round'
    $g.FillPolygon($green, [System.Drawing.PointF[]]$points)
    $g.DrawPolygon($edge, [System.Drawing.PointF[]]$points)
    if ($s -ge 32) { $g.FillPath($blue, (Rounded (20 * $u) (88 * $u) (34 * $u) (7 * $u) (3.5 * $u))) }
    $g.Dispose()
    $bmp
}

$frames = foreach ($s in 16, 20, 24, 32, 40, 48, 64, 128, 256) {
    $bmp = New-Frame $s
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    [pscustomobject]@{ Size = $s; Bytes = $ms.ToArray() }
    $bmp.Dispose(); $ms.Dispose()
}
New-Item -ItemType Directory -Force (Split-Path -Parent $icoPath), (Split-Path -Parent $pngPath) | Out-Null
$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($f in $frames) {
    $dim = if ($f.Size -ge 256) { 0 } else { $f.Size }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$f.Bytes.Length); $bw.Write([uint32]$offset)
    $offset += $f.Bytes.Length
}
foreach ($f in $frames) { $bw.Write($f.Bytes) }
$bw.Close(); $fs.Close()
$bmp = New-Frame 96
$bmp.Save($pngPath, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
# The health check routine: a pulse across the same tile.
$bmp = New-Object System.Drawing.Bitmap 96, 96, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = 'AntiAlias'
$g.PixelOffsetMode = 'HighQuality'
$g.FillPath((New-Object System.Drawing.SolidBrush (C '#1C1C1F')), (Rounded 0 0 96 96 21))
$g.FillPath((New-Object System.Drawing.SolidBrush (C '#4FA3E3')), (Rounded 18 76 60 6 3))
$pulse = New-Object System.Drawing.Pen (C '#3FA75A'), ([float]8)
$pulse.LineJoin = 'Round'; $pulse.StartCap = 'Round'; $pulse.EndCap = 'Round'
$line = foreach ($at in @(14, 44), @(30, 44), @(41, 20), @(54, 62), @(64, 44), @(82, 44)) { New-Object System.Drawing.PointF ([float]$at[0]), ([float]$at[1]) }
$g.DrawLines($pulse, [System.Drawing.PointF[]]$line)
$g.Dispose()
$bmp.Save((Join-Path $root 'RevoBIM.NightShift\health.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
Write-Host "Wrote $icoPath, $pngPath and health.png"
