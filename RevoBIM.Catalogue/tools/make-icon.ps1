# Draws the RevoBIM Family Catalogue app icon: RevoBIM.Catalogue\Resources\catalogue.ico (16 to 256 px).
#
# The RevoBIM tile and palette (dark tile, blue / orange / green, as installer\make-assets.ps1 draws the
# add-in's mark), arranged as a catalogue: four family cards, each a picture with its name line under it.
# Run it after changing the drawing, then build the app. -Preview <name.png> also saves each frame as name.<size>.png.
#
# NOTE: keep this file ASCII. Windows PowerShell 5.1 reads BOM-less UTF-8 as ANSI.
param([string]$Preview)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$icoPath = Join-Path (Split-Path -Parent $PSScriptRoot) 'RevoBIM.Catalogue\Resources\catalogue.ico'

function C([string]$hex) { [System.Drawing.ColorTranslator]::FromHtml($hex) }
$tile   = C '#1C1C1F'
$blue   = C '#4FA3E3'
$orange = C '#E8912D'
$green  = C '#3FA75A'
$line   = [System.Drawing.Color]::FromArgb(235, 255, 255, 255)

function Fill-RoundRect($g, $color, [float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = [Math]::Min($r * 2, [Math]::Min($w, $h))
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    $brush = New-Object System.Drawing.SolidBrush $color
    $g.FillPath($brush, $p)
    $brush.Dispose(); $p.Dispose()
}

# One frame, drawn at its own size so the small ones stay crisp. $detail = the name line on each card
# (left out of the smallest frames, where it would only blur).
function New-Frame([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $u = $s / 109.0                                   # the same 109-unit tile as the RevoBIM mark
    Fill-RoundRect $g $tile 0 0 $s $s (24 * $u)
    $detail = $s -ge 32
    $card = 31.0; $gap = 7.0; $pad = 20.0
    $colours = @($blue, $orange, $green, $blue)
    for ($i = 0; $i -lt 4; $i++) {
        $x = ($pad + ($i % 2) * ($card + $gap)) * $u
        $y = ($pad + [Math]::Floor($i / 2) * ($card + $gap)) * $u
        Fill-RoundRect $g $colours[$i] $x $y ($card * $u) ($card * $u) (6 * $u)
        if ($detail) { Fill-RoundRect $g $line ($x + 6 * $u) ($y + 20.5 * $u) (19 * $u) (4.5 * $u) (2.2 * $u) }
    }
    $g.Dispose()
    $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$frames = foreach ($s in $sizes) {
    $bmp = New-Frame $s
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($Preview) { $bmp.Save(($Preview -replace '\.png$', ".$s.png"), [System.Drawing.Imaging.ImageFormat]::Png) }
    [pscustomobject]@{ Size = $s; Bytes = $ms.ToArray() }
    $bmp.Dispose(); $ms.Dispose()
}

New-Item -ItemType Directory -Force (Split-Path -Parent $icoPath) | Out-Null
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
Write-Host "Wrote $icoPath ($($frames.Count) frames)"
