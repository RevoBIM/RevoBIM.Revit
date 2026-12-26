<#
.SYNOPSIS
  Puts "RevoBIM Redline" on the desktop and in the Start menu, for a copy put there by publish.ps1 -Deploy.
  The installer makes the same two shortcuts itself, with the same names, so they are replaced and not doubled.
#>
# NOTE: keep this file ASCII. Windows PowerShell 5.1 reads BOM-less UTF-8 as ANSI.
$ErrorActionPreference = 'Stop'
$app = Join-Path $env:APPDATA 'RevoBIM\RedlineApp'
$exe = Join-Path $app 'Redline.exe'
if (-not (Test-Path $exe)) { throw "RevoBIM Redline is not in $app. Run publish.ps1 -Deploy first." }
$shell = New-Object -ComObject WScript.Shell
foreach ($place in 'Desktop', 'Programs') {
    $file = Join-Path ([Environment]::GetFolderPath($place)) 'RevoBIM Redline.lnk'
    $link = $shell.CreateShortcut($file)
    $link.TargetPath = $exe; $link.WorkingDirectory = $app; $link.IconLocation = "$exe,0"
    $link.Description = 'Look through PDF drawings, mark them up and print to scale'
    $link.Save()
    Write-Host "Shortcut: $file"
}
Write-Host "Redline $((Get-Item $exe).VersionInfo.ProductVersion), engines: $(@(Get-ChildItem (Join-Path $app 'engines')).Count)"
