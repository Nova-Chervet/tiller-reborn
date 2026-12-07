@echo off
cd /d "%~dp0"
where dotnet >nul 2>nul || (
  echo The .NET SDK is not installed. Run first:
  echo     winget install Microsoft.DotNet.SDK.10
  pause
  exit /b 1
)
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
if errorlevel 1 (
  echo.
  echo Build failed: see the error message above.
  pause
  exit /b 1
)
echo.
echo OK : publish\Tiller.exe
start "" "publish\Tiller.exe"
