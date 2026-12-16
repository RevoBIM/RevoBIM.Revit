<#
.SYNOPSIS
  Builds the RevoBIM IFC Converter app (test), runs its own checks (no Revit needed) and copies it to RevoBIM.IfcConverter\publish\.
.PARAMETER Deploy
  Also copy it to %AppData%\RevoBIM\IfcConverterApp\, with a Start menu shortcut. Close the app first.
#>
# NOTE: keep this file ASCII. Windows PowerShell 5.1 reads BOM-less UTF-8 as ANSI.
param([switch]$Deploy)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'publish'
dotnet build (Join-Path $root 'RevoBIM.IfcConverter\RevoBIM.IfcConverter.csproj') -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }
$bin = Join-Path $root 'RevoBIM.IfcConverter\bin\Release\net48'
$exe = Join-Path $bin 'RevoBIM.IfcConverter.exe'

$report = Join-Path ([IO.Path]::GetTempPath()) ('RevoBIM_IfcConverter_selftest_' + [Guid]::NewGuid().ToString('N') + '.txt')
$run = Start-Process $exe -ArgumentList '--selftest', "`"$report`"" -Wait -PassThru
if (Test-Path $report) { Get-Content $report | Write-Host; Remove-Item $report -Confirm:$false }
if ($run.ExitCode -ne 0) { throw 'RevoBIM IFC Converter selftest failed' }

New-Item -ItemType Directory -Force $out | Out-Null
Copy-Item (Join-Path $bin 'RevoBIM.IfcConverter.exe*') $out -Force
Write-Host "Published -> $out"
if ($Deploy) {
    $app = Join-Path $env:APPDATA 'RevoBIM\IfcConverterApp'
    New-Item -ItemType Directory -Force $app | Out-Null
    Copy-Item (Join-Path $out 'RevoBIM.IfcConverter.exe*') $app -Force
    $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path ([Environment]::GetFolderPath('Programs')) 'RevoBIM IFC Converter (test).lnk'))
    $shortcut.TargetPath = Join-Path $app 'RevoBIM.IfcConverter.exe'
    $shortcut.WorkingDirectory = $app
    $shortcut.Description = 'Convert IFC files to Revit models'
    $shortcut.Save()
    Write-Host "Deployed -> $app"
}
