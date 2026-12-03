@echo off
setlocal
cd /d "%~dp0"

if not exist "MiniOCR.exe" (
    call build.bat
    if errorlevel 1 exit /b 1
)

echo [MiniOCR] Starting MiniOCR...
start "" "MiniOCR.exe"
endlocal
