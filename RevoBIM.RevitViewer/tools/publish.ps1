<#
.SYNOPSIS
  Builds the RevoBIM Revit Viewer, runs its own checks and those of its page (no Revit needed) and copies it to RevoBIM.RevitViewer\publish\.
.PARAMETER Deploy
  Also copy it to %AppData%\RevoBIM\RevitViewerApp\, with a Start menu shortcut. Close the app first. The IFC Converter opens it from there.
#>
# NOTE: keep this file ASCII. Windows PowerShell 5.1 reads BOM-less UTF-8 as ANSI.
param([switch]$Deploy)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'publish'
$project = Join-Path $root 'RevoBIM.RevitViewer'
dotnet build (Join-Path $project 'RevoBIM.RevitViewer.csproj') -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }
$bin = Join-Path $project 'bin\Release\net48'
$exe = Join-Path $bin 'RevoBIM.RevitViewer.exe'

$report = Join-Path ([IO.Path]::GetTempPath()) ('RevoBIM_RevitViewer_' + [Guid]::NewGuid().ToString('N'))
$run = Start-Process $exe -ArgumentList '--selftest', "`"$report.txt`"" -Wait -PassThru
if (Test-Path "$report.txt") { Get-Content "$report.txt" | Write-Host }
if ($run.ExitCode -ne 0) { throw 'RevoBIM Revit Viewer selftest failed' }
foreach ($test in @('sample', 'check.js'), @('ifc', 'check-ifc.js')) {
    $run = Start-Process $exe -ArgumentList '--view', $test[0], "`"$report.png`"", "`"$(Join-Path $project ('Tests\' + $test[1]))`"" -Wait -PassThru
    if (Test-Path "$report.png.txt") { Get-Content "$report.png.txt" | Write-Host }
    Remove-Item "$report*" -Confirm:$false
    if ($run.ExitCode -ne 0) { throw "The checks of the Revit Viewer page failed ($($test[1]))" }
}
# CoordScape: a live file written twice, as the add-in does after each update.
$run = Start-Process $exe -ArgumentList '--view', 'live', "`"$report.png`"" -Wait -PassThru
if (Test-Path "$report.png.txt") { Get-Content "$report.png.txt" | Write-Host }
Remove-Item "$report*" -Confirm:$false
if ($run.ExitCode -ne 0) { throw 'The live view check of the Revit Viewer failed (CoordScape)' }

# The exe, what its page runs on, and the page.
function Copy-App($from, $to) {
    New-Item -ItemType Directory -Force $to | Out-Null
    foreach ($name in 'RevoBIM.RevitViewer.exe', 'RevoBIM.RevitViewer.exe.config', 'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.Wpf.dll', 'WebView2Loader.dll') {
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
    $app = Join-Path $env:APPDATA 'RevoBIM\RevitViewerApp'
    Copy-App $out $app
    $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path ([Environment]::GetFolderPath('Programs')) 'RevoBIM Revit Viewer.lnk'))
    $shortcut.TargetPath = Join-Path $app 'RevoBIM.RevitViewer.exe'
    $shortcut.WorkingDirectory = $app
    $shortcut.Description = 'View Revit, IFC and NWC models in 3D'
    $shortcut.Save()
    Write-Host "Deployed -> $app"
}
