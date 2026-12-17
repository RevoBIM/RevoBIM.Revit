<#
.SYNOPSIS
  Builds the RevoBIM Night Shift app, runs its own checks (no Revit needed) and copies it to RevoBIM.NightShift\publish\.
.PARAMETER Deploy
  Also copy it to %AppData%\RevoBIM\NightShiftApp\, with a Start menu shortcut. Close the app first.
#>
# NOTE: keep this file ASCII. Windows PowerShell 5.1 reads BOM-less UTF-8 as ANSI.
param([switch]$Deploy)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'publish'
dotnet build (Join-Path $root 'RevoBIM.NightShift\RevoBIM.NightShift.csproj') -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }
$bin = Join-Path $root 'RevoBIM.NightShift\bin\Release\net48'

$report = Join-Path ([IO.Path]::GetTempPath()) ('RevoBIM_NightShift_selftest_' + [Guid]::NewGuid().ToString('N') + '.txt')
$run = Start-Process (Join-Path $bin 'RevoBIM.NightShift.exe') -ArgumentList '--selftest', "`"$report`"" -Wait -PassThru
if (Test-Path $report) { Get-Content $report | Write-Host; Remove-Item $report -Confirm:$false }
if ($run.ExitCode -ne 0) { throw 'RevoBIM Night Shift selftest failed' }

function Copy-App($from, $to) {
    New-Item -ItemType Directory -Force $to | Out-Null
    foreach ($name in 'RevoBIM.NightShift.exe', 'RevoBIM.NightShift.exe.config') { Copy-Item (Join-Path $from $name) $to -Force }
}
Copy-App $bin $out
Write-Host "Published -> $out"
if ($Deploy) {
    $app = Join-Path $env:APPDATA 'RevoBIM\NightShiftApp'
    Copy-App $out $app
    $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path ([Environment]::GetFolderPath('Programs')) 'RevoBIM Night Shift.lnk'))
    $shortcut.TargetPath = Join-Path $app 'RevoBIM.NightShift.exe'
    $shortcut.WorkingDirectory = $app
    $shortcut.Description = 'Open Revit models at a set time and run routines on them'
    $shortcut.Save()
    Write-Host "Deployed -> $app"
}
