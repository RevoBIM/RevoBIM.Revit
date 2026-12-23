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
dotnet build (Join-Path $root 'RevoBIM.DwgReader\RevoBIM.DwgReader.csproj') -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet build of the DWG reader failed ($LASTEXITCODE)" }
$reader = Join-Path $root 'RevoBIM.DwgReader\bin\Release\net8.0'
New-Item -ItemType Directory -Force (Join-Path $bin 'Dwg') | Out-Null
foreach ($name in 'RevoBIM.DwgReader.exe', 'RevoBIM.DwgReader.dll', 'RevoBIM.DwgReader.runtimeconfig.json', 'RevoBIM.DwgReader.deps.json', 'ACadSharp.dll', 'ACadSharp-LICENSE.txt') { Copy-Item (Join-Path $reader $name) (Join-Path $bin 'Dwg') -Force }

$report = Join-Path ([IO.Path]::GetTempPath()) ('RevoBIM_MarkupToRvt_selftest_' + [Guid]::NewGuid().ToString('N') + '.txt')
$run = Start-Process (Join-Path $bin 'RevoBIM.MarkupToRvt.exe') -ArgumentList '--selftest', "`"$report`"" -Wait -PassThru
if (Test-Path $report) { Get-Content $report | Write-Host; Remove-Item $report -Confirm:$false }
if ($run.ExitCode -ne 0) { throw 'RevoBIM Markup to RVT selftest failed' }

function Copy-App($from, $to) {
    New-Item -ItemType Directory -Force $to | Out-Null
    New-Item -ItemType Directory -Force (Join-Path $to 'Dwg') | Out-Null
    Copy-Item (Join-Path $from 'Dwg\*') (Join-Path $to 'Dwg') -Force
    foreach ($name in 'RevoBIM.MarkupToRvt.exe', 'RevoBIM.MarkupToRvt.exe.config', 'pdfium.dll', 'pdfium-LICENSES.txt') { if (Test-Path (Join-Path $from $name)) { Copy-Item (Join-Path $from $name) $to -Force } }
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
