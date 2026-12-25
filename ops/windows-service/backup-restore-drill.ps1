<#
.SYNOPSIS
Executes an automated AES-256-GCM decrypt + SHA-256 + disposable PostgreSQL pg_restore drill on the newest .dcbackup archive.
#>
param(
    [string]$InstallDir = "C:\Program Files\DiCoProMPC",
    [string]$BackupDir = "C:\ProgramData\DiCoProMPC\backups",
    [string]$BackupFile = ""
)

$ErrorActionPreference = "Stop"

$exePath = Join-Path $InstallDir "DiCoPro.Host.exe"
if (-not (Test-Path $exePath)) {
    throw "DiCoPro.Host.exe not found at $exePath."
}

if ([string]::IsNullOrWhiteSpace($BackupFile)) {
    $latest = Get-ChildItem -Path $BackupDir -Filter "*.dcbackup" -ErrorAction SilentlyContinue | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
    if (-not $latest) {
        throw "No .dcbackup archive found in $BackupDir."
    }
    $BackupFile = $latest.FullName
}

Write-Host "Running automated restore drill on: $BackupFile"
& $exePath --verify-backup "$BackupFile"
if ($LASTEXITCODE -ne 0) {
    throw "Encrypted backup restore drill FAILED with exit code $LASTEXITCODE."
}
Write-Host "Encrypted backup restore drill PASSED."
