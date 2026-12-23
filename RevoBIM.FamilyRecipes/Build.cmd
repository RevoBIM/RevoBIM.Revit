@echo off
rem Builds the tool into the App folder next to this file.
cd /d "%~dp0"
dotnet publish src\RevitFamilyRecipes.csproj -c Release -r win-x64 --self-contained false -o App
if errorlevel 1 (echo. & echo The build failed. Copy the text above to Claude Code. & pause & exit /b 1)
echo.
echo Done: App\RevitFamilyRecipes.exe
start "" "App\RevitFamilyRecipes.exe"
