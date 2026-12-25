@echo off
setlocal
title DiCoPro MPC — Local Cooperative Server Installer

:: Auto-elevate to Administrator (UAC)
net session >nul 2>&1
if %errorlevel% neq 0 (
    echo Requesting Administrator permissions for Windows Service & Program Files setup...
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install-DiCoPro.ps1" -UsbRoot "%~dp0"
set EXIT_CODE=%errorlevel%
echo.
if %EXIT_CODE% neq 0 (
    echo [ERROR] Installation did not complete (exit code %EXIT_CODE%). Review the message above.
) else (
    echo [OK] DiCoPro MPC installation completed cleanly.
)
pause
exit /b %EXIT_CODE%
