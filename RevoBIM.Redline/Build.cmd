@echo off
rem Checks and builds RevoBIM Redline into the publish folder, then opens it.
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File tools\publish.ps1
if errorlevel 1 (echo. & echo The build failed. Copy the text above to Claude Code. & pause & exit /b 1)
start "" "publish\Redline.exe"
