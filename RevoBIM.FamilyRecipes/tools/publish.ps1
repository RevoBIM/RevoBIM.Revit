<#
.SYNOPSIS
  Runs the Revit Family Recipes bench, builds the app (Release, with .NET 10 inside it, so a PC needs nothing else) and puts
  it in RevoBIM.FamilyRecipes\publish\, where installer\RevoBIM.iss picks it up.

  The bench opens the real windows for about half a minute. Leave them alone until it ends.

.PARAMETER Deploy
  Also copy it to %AppData%\RevoBIM\FamilyRecipesApp\, where the add-in's Family Recipes button looks for it.
  Close the app first. A disciplines.json you changed there is kept as disciplines.previous.json.
#>
# NOTE: keep this file ASCII. Windows PowerShell 5.1 reads BOM-less UTF-8 as ANSI.
param([switch]$Deploy)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out  = Join-Path $root 'publish'
$app  = Join-Path $env:APPDATA 'RevoBIM\FamilyRecipesApp'

if ($Deploy) {
    $exe = Join-Path $app 'RevitFamilyRecipes.exe'
    if (Get-Process RevitFamilyRecipes -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) {
        throw 'Revit Family Recipes is open. Close it, then run this again.'
    }
}

# The bench: logic checks, then the real windows driven from start to finish. Exit code 0 = all passed.
dotnet build (Join-Path $root 'tests\Bench.csproj') -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "The bench did not build ($LASTEXITCODE)" }
& (Join-Path $root 'tests\bin\Release\net10.0-windows\Bench.exe') | Where-Object { $_ -match '^(FAIL|UNHANDLED|SKETCH |DRIVE |All checks passed|\d+ checks FAILED)' } | ForEach-Object { Write-Host $_ }
if ($LASTEXITCODE -ne 0) { throw 'Revit Family Recipes bench failed' }

if (Test-Path $out) { Remove-Item $out -Recurse -Force -Confirm:$false }
dotnet publish (Join-Path $root 'src\RevitFamilyRecipes.csproj') -c Release -r win-x64 --self-contained true -o $out --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
foreach ($name in 'RevitFamilyRecipes.exe', 'RevitFamilyRecipes.dll', 'ACadSharp.dll', 'pdfium.dll', 'disciplines.json', 'coreclr.dll') {
    if (-not (Test-Path (Join-Path $out $name))) { throw "Expected $name was not published" }
}
$version = (Get-Item (Join-Path $out 'RevitFamilyRecipes.exe')).VersionInfo.ProductVersion
Write-Host "Published Revit Family Recipes $version -> $out"

if ($Deploy) {
    New-Item -ItemType Directory -Force $app | Out-Null
    $list = Join-Path $app 'disciplines.json'
    if ((Test-Path $list) -and (Get-FileHash $list).Hash -ne (Get-FileHash (Join-Path $out 'disciplines.json')).Hash) {
        Copy-Item $list (Join-Path $app 'disciplines.previous.json') -Force
        Write-Host 'disciplines.json there was different: the old one is kept as disciplines.previous.json'
    }
    # The old build goes first, so nothing from an earlier .NET stays beside the new one.
    Get-ChildItem $app | Where-Object { $_.Name -ne 'disciplines.previous.json' } | Remove-Item -Recurse -Force -Confirm:$false
    Copy-Item (Join-Path $out '*') $app -Recurse -Force
    Write-Host "Deployed -> $app"
}
