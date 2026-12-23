# Draws the app's icon: the ribbon button's sheet with a markup on it and the duct it becomes, on the dark tile of the RevoBIM apps.
# NOTE: keep this file ASCII. Windows PowerShell 5.1 reads BOM-less UTF-8 as ANSI.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$app = Join-Path (Split-Path -Parent $PSScriptRoot) 'RevoBIM.MarkupToRvt'
function C($hex) { [System.Drawing.ColorTranslator]::FromHtml($hex) }
function New-Frame([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    $g.ScaleTransform([float]($s / 96), [float]($s / 96))
    $tile = New-Object System.Drawing.Drawing2D.GraphicsPath
    foreach ($a in @(0, 0, 180), @(54, 0, 270), @(54, 54, 0), @(0, 54, 90)) { $tile.AddArc([float]$a[0], [float]$a[1], [float]42, [float]42, [float]$a[2], [float]90) }
    $tile.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush (C '#1C1C1F')), $tile)
    $sheet = foreach ($p in @(22, 14), @(56, 14), @(72, 30), @(72, 82), @(22, 82)) { New-Object System.Drawing.PointF ([float]$p[0]), ([float]$p[1]) }
    $pen = New-Object System.Drawing.Pen (C '#F2F4F7'), ([float]5); $pen.LineJoin = 'Round'
    $g.DrawPolygon($pen, [System.Drawing.PointF[]]$sheet)
    $mark = New-Object System.Drawing.Pen (C '#E8912D'), ([float]7); $mark.StartCap = 'Round'; $mark.EndCap = 'Round'
    $g.DrawLine($mark, 33, 38, 52, 38)
    $g.FillRectangle((New-Object System.Drawing.SolidBrush (C '#4FA3E3')), 32, 52, 52, 18)
    $gap = New-Object System.Drawing.SolidBrush (C '#1C1C1F')
    if ($s -ge 24) { $g.FillRectangle($gap, 48, 52, 3, 18); $g.FillRectangle($gap, 66, 52, 3, 18) }
    $g.Dispose()
    $bmp
}
$frames = foreach ($s in 16, 20, 24, 32, 40, 48, 64, 128, 256) {
    $bmp = New-Frame $s; $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    [pscustomobject]@{ Size = $s; Bytes = $ms.ToArray() }
    $bmp.Dispose()
}
$bw = New-Object System.IO.BinaryWriter ([System.IO.File]::Create((Join-Path $app 'markuptorvt.ico')))
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($f in $frames) {
    $dim = $f.Size % 256
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$f.Bytes.Length); $bw.Write([uint32]$offset); $offset += $f.Bytes.Length
}
foreach ($f in $frames) { $bw.Write($f.Bytes) }
$bw.Close()
New-Item -ItemType Directory -Force (Join-Path $app 'Resources') | Out-Null
$bmp = New-Frame 96; $bmp.Save((Join-Path $app 'Resources\icon.png'), [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
Write-Host 'Wrote markuptorvt.ico and Resources\icon.png'
