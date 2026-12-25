@echo off
setlocal
title DiCoPro MPC — Encrypted Backup Restore Drill

net session >nul 2>&1
if %errorlevel% neq 0 (
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)

powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Program Files\DiCoProMPC\ops\windows-service\backup-restore-drill.ps1" -InstallDir "C:\Program Files\DiCoProMPC" -BackupDir "C:\ProgramData\DiCoProMPC\backups"
echo.
pause
