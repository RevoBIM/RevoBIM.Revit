<#
.SYNOPSIS
  Draws src\Assets\icon.png, icon.dark.png and Redline.ico: a drawing sheet, half light and half dark, with an orange review cloud.
#>
# NOTE: keep this file ASCII. Windows PowerShell 5.1 reads BOM-less UTF-8 as ANSI.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$to = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\Assets'
New-Item -ItemType Directory -Force $to | Out-Null

function New-Icon([int]$size, [string]$edge) {
    $b = New-Object Drawing.Bitmap $size, $size
    $g = [Drawing.Graphics]::FromImage($b); $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.ScaleTransform($size / 32, $size / 32)
    $colour = { param($c) [Drawing.ColorTranslator]::FromHtml($c) }
    $blue = New-Object Drawing.Pen (& $colour $edge), 2.4
    $g.FillRectangle((New-Object Drawing.SolidBrush (& $colour '#F4F6F9')), 3, 3, 13, 26)
    $g.FillRectangle((New-Object Drawing.SolidBrush (& $colour '#222933')), 16, 3, 13, 26)
    $g.DrawRectangle($blue, 3, 3, 26, 26)
    # The cloud: bumps round an ellipse, each one an arc facing out.
    $pen = New-Object Drawing.Pen (& $colour '#E8912D'), 2.6; $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $n = 8
    for ($i = 0; $i -lt $n; $i++) {
        $a = 2 * [Math]::PI * $i / $n; $x = 16 + 6.6 * [Math]::Cos($a); $y = 16 + 5.4 * [Math]::Sin($a)
        $g.DrawArc($pen, [single]($x - 2.9), [single]($y - 2.9), 5.8, 5.8, [single]($a * 180 / [Math]::PI - 95), 190)
    }
    $g.Dispose(); $b
}
function Get-Png($b) { $m = New-Object IO.MemoryStream; $b.Save($m, [Drawing.Imaging.ImageFormat]::Png); , $m.ToArray() }

[IO.File]::WriteAllBytes("$to\icon.png", (Get-Png (New-Icon 256 '#1B72BE')))
[IO.File]::WriteAllBytes("$to\icon.dark.png", (Get-Png (New-Icon 256 '#5AAEEB')))
$sizes = 16, 20, 24, 32, 48, 64, 256; $pngs = @(); foreach ($s in $sizes) { $pngs += , (Get-Png (New-Icon $s '#1B72BE')) }
$out = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count); $at = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $w.Write([byte]($sizes[$i] % 256)); $w.Write([byte]($sizes[$i] % 256)); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$at); $at += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write([byte[]]$p) }
[IO.File]::WriteAllBytes("$to\Redline.ico", $out.ToArray())
Write-Host "Icons -> $to"
