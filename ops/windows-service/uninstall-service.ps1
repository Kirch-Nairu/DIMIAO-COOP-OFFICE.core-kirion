<#
.SYNOPSIS
Stops and uninstalls the DiCoPro MPC Windows Service while preserving the PostgreSQL database and encrypted backup archive directory.
#>
param(
    [string]$ServiceName = "DiCoProMPC"
)

$ErrorActionPreference = "Stop"

if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
    Write-Host "Stopping service '$ServiceName'..."
    Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
    sc.exe delete $ServiceName | Out-Null
    Write-Host "Service '$ServiceName' removed. PostgreSQL data and backups remain untouched."
} else {
    Write-Host "Service '$ServiceName' is not installed."
}
