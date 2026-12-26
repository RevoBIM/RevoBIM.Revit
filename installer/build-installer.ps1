# Builds the Release DLL for every Revit version, then compiles the Inno Setup installer.
# Output: dist\RevoBIM_Tools-<version>.exe  (installs Revit 2023, 2024, 2025, 2026 and 2027)
# Usage:  powershell -ExecutionPolicy Bypass -File installer\build-installer.ps1
#         add -SkipBuild to reuse the existing Release DLLs.
param([switch]$SkipBuild)

$ErrorActionPreference = 'Stop'
$root    = Split-Path -Parent $PSScriptRoot
$csproj  = Join-Path $root 'RevoBIM.Revit\RevoBIM.Revit.csproj'
$sln     = Join-Path $root 'RevoBIM.Revit.sln'

# Revit version -> build configuration and output folder (must match RevoBIM.iss)
$builds = [ordered]@{
    '2023' = @{ Config = 'Release R23'; Framework = 'net48' }
    '2024' = @{ Config = 'Release R24'; Framework = 'net48' }
    '2025' = @{ Config = 'Release R25'; Framework = 'net8.0-windows' }
    '2026' = @{ Config = 'Release R26'; Framework = 'net8.0-windows' }
    '2027' = @{ Config = 'Release R27'; Framework = 'net10.0-windows' }
}

# Version comes from the .csproj so the installer and the DLLs always match
[xml]$proj = Get-Content $csproj
$version = $proj.Project.PropertyGroup | Where-Object { $_.Version } |
           Select-Object -First 1 -ExpandProperty Version
if (-not $version) { throw "No <Version> found in $csproj" }

foreach ($year in $builds.Keys) {
    $b = $builds[$year]
    if (-not $SkipBuild) {
        Write-Host "Building Revit $year ($($b.Config))"
        dotnet build $sln -c $b.Config
        if ($LASTEXITCODE -ne 0) { throw "dotnet build failed for Revit $year" }
        # Note: the post-build copy to %AppData% warns (not fails) when Revit has the DLL open.
    }
    $dll = Join-Path $root "RevoBIM.Revit\bin\$($b.Config)\$($b.Framework)\RevoBIM.Revit.dll"
    if (-not (Test-Path $dll)) { throw "Release DLL for Revit $year not found: $dll" }
}

# The RevoBIM Arcade (standalone exe, one for every Revit version). It is installed silently:
# no wizard page. Publish it, and refuse to package it if its own logic checks fail.
$arcadeExe = Join-Path $root 'RevoBIM.Arcade\publish\RevoBIM.Arcade.exe'
if (-not $SkipBuild) {
    Write-Host 'Publishing RevoBIM Arcade'
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'RevoBIM.Arcade\tools\publish.ps1')
    if ($LASTEXITCODE -ne 0) { throw 'RevoBIM Arcade publish failed' }
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'RevoBIM.Arcade\tools\selftest.ps1') -SkipLaunch
    if ($LASTEXITCODE -ne 0) { throw 'RevoBIM Arcade selftest failed' }
}
if (-not (Test-Path $arcadeExe)) { throw "RevoBIM Arcade exe not found: $arcadeExe (run without -SkipBuild)" }

# The RevoBIM Family Catalogue app (standalone exe, an optional task in the wizard). Its publish script
# builds it and refuses to hand it over if the app's own logic checks fail.
$catalogueExe = Join-Path $root 'RevoBIM.Catalogue\publish\RevoBIM.Catalogue.exe'
if (-not $SkipBuild) {
    Write-Host 'Publishing RevoBIM Family Catalogue'
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'RevoBIM.Catalogue\tools\publish.ps1')
    if ($LASTEXITCODE -ne 0) { throw 'RevoBIM Family Catalogue publish failed' }
}
if (-not (Test-Path $catalogueExe)) { throw "RevoBIM Family Catalogue exe not found: $catalogueExe (run without -SkipBuild)" }

# The RevoBIM IFC Converter and RevoBIM Revit Viewer apps (optional, one task in the wizard), checked in the same way.
foreach ($app in 'IfcConverter', 'RevitViewer') {
    if (-not $SkipBuild) {
        Write-Host "Publishing RevoBIM $app"
        & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root "RevoBIM.$app\tools\publish.ps1")
        if ($LASTEXITCODE -ne 0) { throw "RevoBIM $app publish failed" }
    }
    foreach ($file in "RevoBIM.$app.exe", 'WebView2Loader.dll', 'Viewer\index.html') {
        if (-not (Test-Path (Join-Path $root "RevoBIM.$app\publish\$file"))) { throw "RevoBIM $app is not complete, $file is missing (run without -SkipBuild)" }
    }
}

# The RevoBIM Night Shift app (optional, a task of its own in the wizard), checked in the same way.
$nightShiftExe = Join-Path $root 'RevoBIM.NightShift\publish\RevoBIM.NightShift.exe'
if (-not $SkipBuild) {
    Write-Host 'Publishing RevoBIM Night Shift'
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'RevoBIM.NightShift\tools\publish.ps1')
    if ($LASTEXITCODE -ne 0) { throw 'RevoBIM Night Shift publish failed' }
}
if (-not (Test-Path $nightShiftExe)) { throw "RevoBIM Night Shift exe not found: $nightShiftExe (run without -SkipBuild)" }

# The Revit Family Recipes app (optional, a task of its own in the wizard), checked in the same way: its bench opens its windows for half a minute.
if (-not $SkipBuild) {
    Write-Host 'Publishing Revit Family Recipes'
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'RevoBIM.FamilyRecipes\tools\publish.ps1')
    if ($LASTEXITCODE -ne 0) { throw 'Revit Family Recipes publish failed' }
}
foreach ($file in 'RevitFamilyRecipes.exe', 'pdfium.dll', 'coreclr.dll') {
    if (-not (Test-Path (Join-Path $root "RevoBIM.FamilyRecipes\publish\$file"))) { throw "Revit Family Recipes is not complete, $file is missing (run without -SkipBuild)" }
}
# RevoBIM Redline (optional, a task of its own in the wizard), checked in the same way.
if (-not $SkipBuild) {
    Write-Host 'Publishing RevoBIM Redline'
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'RevoBIM.Redline\tools\publish.ps1')
    if ($LASTEXITCODE -ne 0) { throw 'RevoBIM Redline publish failed' }
}
foreach ($file in 'Redline.exe', 'pdfium.dll', 'coreclr.dll') {
    if (-not (Test-Path (Join-Path $root "RevoBIM.Redline\publish\$file"))) { throw "RevoBIM Redline is not complete, $file is missing (run without -SkipBuild)" }
}

# Installer artwork (icon + wizard images) from installer\make-assets.ps1
& (Join-Path $PSScriptRoot 'make-assets.ps1')
if ($LASTEXITCODE -ne 0 -and $null -ne $LASTEXITCODE) { throw 'make-assets.ps1 failed' }

$iscc = foreach ($v in '7', '6') {
    "${env:ProgramFiles(x86)}\Inno Setup $v\ISCC.exe"
    "$env:ProgramFiles\Inno Setup $v\ISCC.exe"
    "$env:LOCALAPPDATA\Programs\Inno Setup $v\ISCC.exe"
}
$iscc = $iscc | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 or 7 not found. Install it from https://jrsoftware.org/isinfo.php' }

& $iscc "/DMyAppVersion=$version" (Join-Path $PSScriptRoot 'RevoBIM.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compile failed' }

Write-Host "Installer built: $(Join-Path $root "dist\RevoBIM_Tools-$version.exe")"
