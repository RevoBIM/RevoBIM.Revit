<#
.SYNOPSIS
  Builds the RevoBIM Markup to RVT app, runs its own checks (no Revit needed) and copies it to RevoBIM.MarkupToRvt\publish\.
.PARAMETER Deploy
  Also copy it to %AppData%\RevoBIM\MarkupToRvtApp\, with a Start menu shortcut. Close the app first.
#>
# NOTE: keep this file ASCII. Windows PowerShell 5.1 reads BOM-less UTF-8 as ANSI.
param([switch]$Deploy)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'publish'
dotnet build (Join-Path $root 'RevoBIM.MarkupToRvt\RevoBIM.MarkupToRvt.csproj') -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }
$bin = Join-Path $root 'RevoBIM.MarkupToRvt\bin\Release\net48'

$report = Join-Path ([IO.Path]::GetTempPath()) ('RevoBIM_MarkupToRvt_selftest_' + [Guid]::NewGuid().ToString('N') + '.txt')
$run = Start-Process (Join-Path $bin 'RevoBIM.MarkupToRvt.exe') -ArgumentList '--selftest', "`"$report`"" -Wait -PassThru
if (Test-Path $report) { Get-Content $report | Write-Host; Remove-Item $report -Confirm:$false }
if ($run.ExitCode -ne 0) { throw 'RevoBIM Markup to RVT selftest failed' }

function Copy-App($from, $to) {
    New-Item -ItemType Directory -Force $to | Out-Null
    foreach ($name in 'RevoBIM.MarkupToRvt.exe', 'RevoBIM.MarkupToRvt.exe.config') { if (Test-Path (Join-Path $from $name)) { Copy-Item (Join-Path $from $name) $to -Force } }
}
Copy-App $bin $out
Write-Host "Published -> $out"
if ($Deploy) {
    $app = Join-Path $env:APPDATA 'RevoBIM\MarkupToRvtApp'
    Copy-App $out $app
    $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path ([Environment]::GetFolderPath('Programs')) 'RevoBIM Markup to RVT.lnk'))
    $shortcut.TargetPath = Join-Path $app 'RevoBIM.MarkupToRvt.exe'
    $shortcut.WorkingDirectory = $app
    $shortcut.Description = 'Model from marked-up drawings on plans sent from Revit'
    $shortcut.Save()
    Write-Host "Deployed -> $app"
}
