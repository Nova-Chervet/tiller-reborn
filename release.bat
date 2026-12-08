@echo off
rem Double-click (or: release 1.3.0) to publish a new version. See release.ps1.
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0release.ps1" %*
echo.
pause
