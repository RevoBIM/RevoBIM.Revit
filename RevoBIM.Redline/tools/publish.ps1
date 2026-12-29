<#
.SYNOPSIS
  Runs the RevoBIM Redline bench, builds the app (Release, with .NET inside it, so a PC needs nothing else) and puts it in
  RevoBIM.Redline\publish\. Open publish\Redline.exe to use it.

  The bench opens the real window off the screen for a few seconds.

.PARAMETER Deploy
  Also copy it to %AppData%\RevoBIM\RedlineApp\. Close the app first.
#>
# NOTE: keep this file ASCII. Windows PowerShell 5.1 reads BOM-less UTF-8 as ANSI.
param([switch]$Deploy)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out  = Join-Path $root 'publish'
$app  = Join-Path $env:APPDATA 'RevoBIM\RedlineApp'

$places = @($out); if ($Deploy) { $places += $app }
$snipping = $false
foreach ($place in $places) {
    $exe = Join-Path $place 'Redline.exe'
    # The snipping helper is the same exe and holds its files open. Versions before 0.5 did not have it.
    if ((Test-Path $exe) -and (Get-Item $exe).VersionInfo.FileMinorPart -ge 5) {
        if ($place -eq $app) { $snipping = [bool](Get-CimInstance Win32_Process -Filter "Name='Redline.exe'" | Where-Object { $_.CommandLine -like '*--snip*' -and $_.ExecutablePath -eq $exe }) }
        Start-Process $exe '--snip-stop' -Wait
    }
    if (Get-Process Redline -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) { throw "RevoBIM Redline is open from $place. Close it, then run this again." }
}

dotnet build (Join-Path $root 'tests\Bench.csproj') -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "The bench did not build ($LASTEXITCODE)" }
& (Join-Path $root 'tests\bin\Release\net10.0-windows10.0.19041.0\RedlineBench.exe') | ForEach-Object { Write-Host $_ }
if ($LASTEXITCODE -ne 0) { throw 'RevoBIM Redline bench failed' }

if (Test-Path $out) { Remove-Item $out -Recurse -Force -Confirm:$false }
dotnet publish (Join-Path $root 'src\Redline.csproj') -c Release -r win-x64 --self-contained true -o $out --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
foreach ($name in 'Redline.exe', 'Redline.dll', 'ACadSharp.dll', 'PdfSharp.dll', 'pdfium.dll', 'engines\pdfium1.dll', 'engines\pdfium6.dll', 'coreclr.dll', 'THIRD-PARTY-NOTICES.md', 'pdfium-LICENSES.txt', 'ACadSharp-LICENSE.txt') {
    if (-not (Test-Path (Join-Path $out $name))) { throw "Expected $name was not published" }
}
Write-Host "Published RevoBIM Redline $((Get-Item (Join-Path $out 'Redline.exe')).VersionInfo.ProductVersion) -> $out"

if ($Deploy) {
    # The old build goes first, so nothing from an earlier .NET stays beside the new one.
    if (Test-Path $app) { Get-ChildItem $app | Remove-Item -Recurse -Force -Confirm:$false }
    New-Item -ItemType Directory -Force $app | Out-Null
    Copy-Item (Join-Path $out '*') $app -Recurse -Force
    Write-Host "Deployed -> $app"
    if ($snipping) { Start-Process (Join-Path $app 'Redline.exe') '--snip'; Write-Host 'The snipping helper was started again' }
}
