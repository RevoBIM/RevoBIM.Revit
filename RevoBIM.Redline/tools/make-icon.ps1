<#
.SYNOPSIS
  Draws src\Assets\icon.png, icon.dark.png and Redline.ico, and the Revit button's copies: a red R whose leg is a marker pen
  that has just drawn the line under it.
.PARAMETER Look
  Also saves a sheet of all the sizes, on light and dark, to look at.
#>
# NOTE: keep this file ASCII. Windows PowerShell 5.1 reads BOM-less UTF-8 as ANSI.
param([string]$Look)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent $PSScriptRoot
$to = Join-Path $root 'src\Assets'
$ribbon = Join-Path (Split-Path -Parent $root) 'RevoBIM.Revit\Resources\Redline'
New-Item -ItemType Directory -Force $to | Out-Null

function New-Colour([string]$c) { [Drawing.ColorTranslator]::FromHtml($c) }
function New-Points([double[]]$v) { $p = New-Object 'Drawing.PointF[]' ($v.Length / 2); for ($i = 0; $i -lt $p.Length; $i++) { $p[$i] = New-Object Drawing.PointF $v[2 * $i], $v[2 * $i + 1] }; , $p }

function New-Icon([int]$size, [bool]$dark) {
    $b = New-Object Drawing.Bitmap $size, $size
    $g = [Drawing.Graphics]::FromImage($b); $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.ScaleTransform($size / 256, $size / 256)
    $small = $size -le 24
    $box = New-Object Drawing.RectangleF 0, 0, 256, 256
    $red = New-Object Drawing.Drawing2D.LinearGradientBrush $box, (New-Colour '#F0443C'), (New-Colour '#C4161C'), 60
    $deep = New-Object Drawing.SolidBrush (New-Colour '#8E0F16')
    $tip = New-Object Drawing.SolidBrush (New-Colour $(if ($dark) { '#EEF0F4' } else { '#1C2330' }))

    # Stem and bowl in one piece, with the hole left open.
    $r = New-Object Drawing.Drawing2D.GraphicsPath; $r.FillMode = 'Alternate'
    $r.StartFigure(); $r.AddLine(30, 14, 138, 14); $r.AddArc(78, 14, 134, 134, 270, 180); $r.AddLine(138, 148, 82, 148); $r.AddLine(82, 206, 30, 206); $r.CloseFigure()
    $r.StartFigure(); $r.AddLine(82, 60, 136, 60); $r.AddArc(117, 60, 42, 42, 270, 180); $r.AddLine(136, 102, 82, 102); $r.CloseFigure()
    $g.FillPath($red, $r)

    # The leg is the pen: barrel, a darker collar, and the nib.
    $g.FillPolygon($red, (New-Points @(98, 148, 158, 148, 200, 196, 156, 196)))
    if ($small) { $g.FillPolygon($red, (New-Points @(156, 196, 200, 196, 226, 240, 190, 226))) }
    else {
        $g.FillPolygon($deep, (New-Points @(98, 148, 158, 148, 166, 157, 106, 157)))
        $g.FillPolygon($tip, (New-Points @(160, 201, 204, 201, 228, 241, 190, 226)))
    }

    # The line it drew.
    $pen = New-Object Drawing.Pen $red, $(if ($small) { 26 } else { 18 }); $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $y = $(if ($small) { 238 } else { 240 }); $g.DrawLine($pen, 34, $y, $(if ($small) { 218 } else { 222 }), $y)
    $g.Dispose(); return $b
}

function Get-Png($b) { $m = New-Object IO.MemoryStream; $b.Save($m, [Drawing.Imaging.ImageFormat]::Png); , $m.ToArray() }

foreach ($dark in $false, $true) {
    $name = $(if ($dark) { 'icon.dark.png' } else { 'icon.png' }); $png = Get-Png (New-Icon 256 $dark)
    [IO.File]::WriteAllBytes((Join-Path $to $name), $png); [IO.File]::WriteAllBytes((Join-Path $ribbon $name), $png)
}

# The taskbar and desktop can be light or dark, so the exe uses the nib that shows on both.
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256; $pngs = @(); foreach ($s in $sizes) { $pngs += , (Get-Png (New-Icon $s $false)) }
$m = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $m
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Length); $at = 6 + 16 * $sizes.Length
for ($i = 0; $i -lt $sizes.Length; $i++) {
    $edge = [byte]($sizes[$i] % 256); $w.Write($edge); $w.Write($edge); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$at); $at += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write([byte[]]$p) }
$w.Flush(); [IO.File]::WriteAllBytes((Join-Path $to 'Redline.ico'), $m.ToArray())

if ($Look) {
    $sheet = New-Object Drawing.Bitmap 760, 560; $g = [Drawing.Graphics]::FromImage($sheet)
    $row = 0; foreach ($dark in $false, $true) {
        $back = New-Object Drawing.SolidBrush (New-Colour $(if ($dark) { '#222933' } else { '#F4F6F9' })); $g.FillRectangle($back, 0, $row, 760, 280); $x = 12
        foreach ($s in 256, 128, 64, 48, 32, 24, 16) { $g.DrawImageUnscaled((New-Icon $s $dark), $x, $row + 12); $x += $s + 14 }
        $row += 280
    }
    $g.Dispose(); $sheet.Save($Look, [Drawing.Imaging.ImageFormat]::Png)
}
Write-Host "Icons written to $to and $ribbon"
