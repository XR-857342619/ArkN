@echo off
setlocal
cd /d "%~dp0"

echo [1/3] Checking PyInstaller...
python -m PyInstaller --version >nul 2>nul
if errorlevel 1 (
    echo PyInstaller not found, installing...
    python -m pip install --disable-pip-version-check pyinstaller
    if errorlevel 1 goto fail
)

echo [2/3] Building SkinPackInstaller.exe...
rem Never delete build/, dist/ or spec files belonging to another build.
set "WORK=%~dp0..\..\Library\SkinInstaller-%RANDOM%-%RANDOM%"
mkdir "%WORK%" || goto fail
set "PYINSTALLER_CONFIG_DIR=%WORK%\cache"
python -m PyInstaller --onefile --console --name SkinPackInstaller --specpath "%WORK%" --workpath "%WORK%\build" --distpath "%WORK%\dist" "%~dp0install_pack.py"
if errorlevel 1 goto fail

echo [3/3] Copying exe to tool directory...
copy /Y "%WORK%\dist\SkinPackInstaller.exe" "SkinPackInstaller.exe" >nul
if errorlevel 1 goto fail

echo.
echo Build OK: %~dp0SkinPackInstaller.exe
exit /b 0

:fail
echo.
echo Build FAILED.
exit /b 1
