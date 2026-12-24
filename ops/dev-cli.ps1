<#
.SYNOPSIS
Developer & staging CLI helper for DiCoPro MPC local PostgreSQL database inspection, seeding, staging cut-offs, resets, and encrypted backup restore drills.
.EXAMPLE
.\ops\dev-cli.ps1 status
.\ops\dev-cli.ps1 seed-live -Members 50
.\ops\dev-cli.ps1 stage-cutoff -Members 30
.\ops\dev-cli.ps1 reset -ConfirmReset
.\ops\dev-cli.ps1 verify-backup -BackupFile "C:\ProgramData\DiCoProMPC\backups\dicopro-latest.dcbackup"
#>
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [ValidateSet("status", "seed", "seed-live", "stage-cutoff", "reset", "verify-backup")]
    [string]$Command,

    [int]$Members = 25,
    [string]$BackupFile = "",
    [switch]$ConfirmReset
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$hostProj = Join-Path $repoRoot "src\DiCoPro.Host\DiCoPro.Host.csproj"

# Never overwrite an already-configured non-Development environment (OS env or local .env)
$configuredEnv = $env:ASPNETCORE_ENVIRONMENT
if ([string]::IsNullOrWhiteSpace($configuredEnv)) {
    $dotEnvCandidates = @(
        (Join-Path $repoRoot ".env"),
        (Join-Path $repoRoot "src\DiCoPro.Host\.env")
    )
    foreach ($candidate in $dotEnvCandidates) {
        if (Test-Path $candidate) {
            foreach ($line in Get-Content $candidate) {
                if ($line -match '^\s*(?:export\s+)?ASPNETCORE_ENVIRONMENT\s*=\s*["'']?([^"''#\r\n]+)') {
                    $configuredEnv = $Matches[1].Trim()
                    break
                }
            }
        }
        if (-not [string]::IsNullOrWhiteSpace($configuredEnv)) { break }
    }
}

$isMutatingDevCommand = $Command -in @("seed", "seed-live", "stage-cutoff", "reset")
if (-not [string]::IsNullOrWhiteSpace($configuredEnv) -and $configuredEnv -ine "Development") {
    if ($isMutatingDevCommand) {
        throw "BLOCKED: ASPNETCORE_ENVIRONMENT is set to '$configuredEnv'. Refusing to run mutating dev CLI command '$Command' outside Development."
    }
} elseif ([string]::IsNullOrWhiteSpace($configuredEnv) -and $isMutatingDevCommand) {
    $env:ASPNETCORE_ENVIRONMENT = "Development"
}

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
        if (-not $ConfirmReset) {
            throw "BLOCKED: Destructive local schema reset requires explicit -ConfirmReset switch (e.g., .\ops\dev-cli.ps1 reset -ConfirmReset)."
        }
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
