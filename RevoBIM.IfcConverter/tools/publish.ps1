<#
.SYNOPSIS
  Builds the RevoBIM IFC Converter app, runs its own checks (no Revit needed) and copies it to RevoBIM.IfcConverter\publish\.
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

# The exe, what the 3D viewer runs on, and the viewer's own page.
function Copy-App($from, $to) {
    New-Item -ItemType Directory -Force $to | Out-Null
    foreach ($name in 'RevoBIM.IfcConverter.exe', 'RevoBIM.IfcConverter.exe.config', 'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.Wpf.dll', 'WebView2Loader.dll') {
        $file = Join-Path $from $name
        if (-not (Test-Path $file)) { $file = Join-Path $from ('runtimes\win-x64\native\' + $name) }
        Copy-Item $file $to -Force
    }
    $page = Join-Path $to 'Viewer'
    if (Test-Path $page) { Remove-Item $page -Recurse -Force -Confirm:$false }
    Copy-Item (Join-Path $from 'Viewer') $page -Recurse -Force
}
Copy-App $bin $out
Write-Host "Published -> $out"
if ($Deploy) {
    $app = Join-Path $env:APPDATA 'RevoBIM\IfcConverterApp'
    Copy-App $out $app
    $menu = [Environment]::GetFolderPath('Programs')
    $old = Join-Path $menu 'RevoBIM IFC Converter (test).lnk' # its name up to 0.7.0
    if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Force -Confirm:$false }
    $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path $menu 'RevoBIM IFC Converter.lnk'))
    $shortcut.TargetPath = Join-Path $app 'RevoBIM.IfcConverter.exe'
    $shortcut.WorkingDirectory = $app
    $shortcut.Description = 'Convert IFC files to Revit models'
    $shortcut.Save()
    Write-Host "Deployed -> $app"
}
