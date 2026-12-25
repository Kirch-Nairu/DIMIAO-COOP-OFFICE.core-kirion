@echo off
setlocal
title DiCoPro MPC — Uninstall Service (Preserves Data & Backups)

net session >nul 2>&1
if %errorlevel% neq 0 (
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)

powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$ErrorActionPreference='Stop'; " ^
  "if (Get-Service -Name 'DiCoProMPC' -ErrorAction SilentlyContinue) { Stop-Service -Name 'DiCoProMPC' -Force -ErrorAction SilentlyContinue; sc.exe delete DiCoProMPC | Out-Null; Write-Host 'Windows Service DiCoProMPC removed.' } else { Write-Host 'Service DiCoProMPC is not installed.' }; " ^
  "$shortcut = Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) 'DiCoPro MPC Office.url'; if (Test-Path $shortcut) { Remove-Item $shortcut -Force }; " ^
  "if (Test-Path 'C:\Program Files\DiCoProMPC') { Remove-Item 'C:\Program Files\DiCoProMPC' -Recurse -Force; Write-Host 'Removed C:\Program Files\DiCoProMPC binaries.' }; " ^
  "Write-Host 'SAFE: PostgreSQL database (dicopro_mpc) and C:\ProgramData\DiCoProMPC\backups were NOT deleted.'"
echo.
pause
