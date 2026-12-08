<#
.SYNOPSIS
  Builds the RevoBIM Family Catalogue app (Release, .NET Framework 4.8), runs its own logic checks, and copies the
  exe to RevoBIM.Catalogue\publish\, where installer\RevoBIM.iss picks it up.

.PARAMETER Deploy
  Also copy it to %AppData%\RevoBIM\CatalogueApp\, where the installer puts it and where the Revit tool's
  "Organise library" button looks for it. Close the app first.

.PARAMETER Repository
  A family repository to read (never written) as part of the checks: every family file must give up its
  thumbnail and its Revit version.
#>
param(
    [switch]$Deploy,
    [string]$Repository
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$proj = Join-Path $root 'RevoBIM.Catalogue\RevoBIM.Catalogue.csproj'
$out  = Join-Path $root 'publish'

dotnet build $proj -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }

$bin = Join-Path $root 'RevoBIM.Catalogue\bin\Release\net48'
$exe = Join-Path $bin 'RevoBIM.Catalogue.exe'
if (-not (Test-Path $exe)) { throw "Expected $exe was not produced" }

# The app's own checks: search, sort, tree, every manifest edit, what a harvest keeps. Exit code 0 = all passed.
$report = Join-Path ([IO.Path]::GetTempPath()) ("RevoBIM_Catalogue_selftest_" + [Guid]::NewGuid().ToString('N') + '.txt')
$testArgs = @('--selftest', "`"$report`"")
if ($Repository) { $testArgs += "`"$Repository`"" }
$run = Start-Process $exe -ArgumentList $testArgs -Wait -PassThru
if (Test-Path $report) { Get-Content $report | Where-Object { $_ -match '^(FAIL|ALL PASSED|\d+ FAILED)' } | ForEach-Object { Write-Host $_ }; Remove-Item $report -Confirm:$false }
if ($run.ExitCode -ne 0) { throw 'RevoBIM Family Catalogue selftest failed' }

New-Item -ItemType Directory -Force $out | Out-Null
Copy-Item (Join-Path $bin 'RevoBIM.Catalogue.exe*') $out -Force
$size = [math]::Round((Get-Item $exe).Length / 1KB)
Write-Host "Published RevoBIM.Catalogue.exe ($size KB) -> $out"

if ($Deploy) {
    $app = Join-Path $env:APPDATA 'RevoBIM\CatalogueApp'
    New-Item -ItemType Directory -Force $app | Out-Null
    Copy-Item (Join-Path $out 'RevoBIM.Catalogue.exe*') $app -Force
    Write-Host "Deployed -> $app"
}
