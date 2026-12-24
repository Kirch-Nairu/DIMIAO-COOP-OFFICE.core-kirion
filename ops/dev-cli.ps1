<#
.SYNOPSIS
Developer & staging CLI helper for DiCoPro MPC local PostgreSQL database inspection, seeding, staging cut-offs, resets, and encrypted backup restore drills.
.EXAMPLE
.\ops\dev-cli.ps1 status
.\ops\dev-cli.ps1 seed-live -Members 50
.\ops\dev-cli.ps1 stage-cutoff -Members 30
.\ops\dev-cli.ps1 reset
.\ops\dev-cli.ps1 verify-backup -BackupFile "C:\ProgramData\DiCoProMPC\backups\dicopro-latest.dcbackup"
#>
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [ValidateSet("status", "seed", "seed-live", "stage-cutoff", "reset", "verify-backup")]
    [string]$Command,

    [int]$Members = 25,
    [string]$BackupFile = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$hostProj = Join-Path $repoRoot "src\DiCoPro.Host\DiCoPro.Host.csproj"

$env:ASPNETCORE_ENVIRONMENT = "Development"

switch ($Command) {
    "status" {
        dotnet run --project $hostProj -- --dev-db-status
    }
    "seed" {
        dotnet run --project $hostProj -- --dev-seed --members $Members
    }
    "seed-live" {
        dotnet run --project $hostProj -- --dev-seed --live --members $Members
    }
    "stage-cutoff" {
        dotnet run --project $hostProj -- --dev-stage-cutoff --members $Members
    }
    "reset" {
        dotnet run --project $hostProj -- --dev-reset --confirm-dev
    }
    "verify-backup" {
        if ([string]::IsNullOrWhiteSpace($BackupFile)) {
            throw "Supply -BackupFile <path-to-.dcbackup> for verify-backup."
        }
        dotnet run --project $hostProj -- --verify-backup $BackupFile
    }
}
exit $LASTEXITCODE
