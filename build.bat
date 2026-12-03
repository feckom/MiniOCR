@echo off
setlocal
cd /d "%~dp0"

echo [MiniOCR] Publishing single-file MiniOCR.exe...
if exist "publish\win-x64" rd /s /q "publish\win-x64"

dotnet publish src\MiniOCR.App\MiniOCR.App.csproj -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o publish\win-x64
if errorlevel 1 (
    echo [MiniOCR] Build failed.
    exit /b 1
)

copy /y "publish\win-x64\MiniOCR.exe" "MiniOCR.exe" >nul
if errorlevel 1 (
    echo [MiniOCR] Failed to copy MiniOCR.exe to root directory.
    exit /b 1
)

rd /s /q "publish"
echo [MiniOCR] Build succeeded: MiniOCR.exe
endlocal
