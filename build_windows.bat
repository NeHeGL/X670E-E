@echo off
rem build_windows.bat - builds the Release version of X670E-E (single self-contained .exe) via build.ps1.
rem The GitHub "Release" workflow runs this same script, then zips the .exe with README.md and app_image.jpg.
rem -- the .NET 10 SDK: if it is missing, offer to install it with winget --
dotnet --list-sdks 2>nul | findstr /b "10." >nul
if errorlevel 1 if not defined CI (
    echo The .NET 10 SDK was not found.
    choice /m "Install it now with winget"
    if not errorlevel 2 winget install -e --id Microsoft.DotNet.SDK.10 --accept-package-agreements --accept-source-agreements
    set "PATH=%ProgramFiles%\dotnet;%PATH%"
)

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1"
set "RC=%errorlevel%"
if not defined CI pause
exit /b %RC%
