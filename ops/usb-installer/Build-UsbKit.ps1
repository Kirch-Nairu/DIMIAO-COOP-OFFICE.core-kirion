<#
.SYNOPSIS
Builds a complete, offline-ready Dedicated Technician USB Installer Kit for DiCoPro MPC.
Compiles the React SPA into wwwroot, publishes a self-contained win-x64 .NET 10 release,
assembles the USB folder structure, and generates a SHA256SUMS.txt integrity manifest.

.EXAMPLE
.\ops\usb-installer\Build-UsbKit.ps1
.\ops\usb-installer\Build-UsbKit.ps1 -OutputDir "E:\DiCoProMPC-Installer"
#>
param(
    [string]$OutputDir = "",
    [string]$PostgresInstallerExe = "",
    [switch]$SkipWebBuild
)

$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot "dist\DiCoProMPC-USB-Kit"
}

Write-Host "=== Building DiCoPro MPC Dedicated USB Installer Kit ===" -ForegroundColor Cyan
Write-Host "Repo Root : $repoRoot"
Write-Host "Output    : $OutputDir"

if (-not $SkipWebBuild) {
    Write-Host "[1/4] Building React frontend production bundle into src/DiCoPro.Host/wwwroot..." -ForegroundColor Cyan
    Push-Location $repoRoot
    try {
        npm --prefix web run build
        if ($LASTEXITCODE -ne 0) { throw "Frontend build failed." }
    } finally {
        Pop-Location
    }
}

$payloadDir = Join-Path $OutputDir "payload"
if (Test-Path $payloadDir) {
    Remove-Item -Path $payloadDir -Recurse -Force
}
New-Item -ItemType Directory -Path $payloadDir -Force | Out-Null

Write-Host "[2/4] Publishing self-contained win-x64 .NET 10 release..." -ForegroundColor Cyan
$hostProj = Join-Path $repoRoot "src\DiCoPro.Host\DiCoPro.Host.csproj"
dotnet publish $hostProj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o $payloadDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

Write-Host "[3/4] Assembling USB root launchers, ops helpers & prerequisites directory..." -ForegroundColor Cyan
$usbSrc = Join-Path $repoRoot "ops\usb-installer"
Copy-Item (Join-Path $usbSrc "Install-DiCoPro.bat") $OutputDir -Force
Copy-Item (Join-Path $usbSrc "Install-DiCoPro.ps1") $OutputDir -Force
Copy-Item (Join-Path $usbSrc "Uninstall-DiCoPro.bat") $OutputDir -Force
Copy-Item (Join-Path $usbSrc "Verify-Backup-Drill.bat") $OutputDir -Force
Copy-Item (Join-Path $usbSrc "README-TECHNICIAN-USB.txt") $OutputDir -Force

$opsDst = Join-Path $OutputDir "ops\windows-service"
New-Item -ItemType Directory -Path $opsDst -Force | Out-Null
Copy-Item (Join-Path $repoRoot "ops\windows-service\*") $opsDst -Force

$prereqDir = Join-Path $OutputDir "prerequisites"
New-Item -ItemType Directory -Path $prereqDir -Force | Out-Null
if (-not [string]::IsNullOrWhiteSpace($PostgresInstallerExe) -and (Test-Path $PostgresInstallerExe)) {
    Copy-Item $PostgresInstallerExe $prereqDir -Force
    Write-Host "  Bundled offline PostgreSQL installer: $(Split-Path $PostgresInstallerExe -Leaf)" -ForegroundColor Green
} else {
    Set-Content -Path (Join-Path $prereqDir "PUT-POSTGRESQL-16-INSTALLER-HERE.txt") -Value @"
Drop the official EnterpriseDB PostgreSQL 16 Windows x64 installer (postgresql-16.x-windows-x64.exe)
into this folder so Install-DiCoPro.bat can install PostgreSQL 16 completely offline on client office PCs.
"@ -Encoding UTF8
}

Write-Host "[4/4] Generating SHA256SUMS.txt integrity manifest..." -ForegroundColor Cyan
$manifestLines = New-Object System.Collections.Generic.List[string]
$filesToHash = @(
    "Install-DiCoPro.bat",
    "Install-DiCoPro.ps1",
    "Uninstall-DiCoPro.bat",
    "Verify-Backup-Drill.bat",
    "payload\DiCoPro.Host.exe",
    "payload\DiCoPro.Host.dll",
    "payload\wwwroot\index.html"
)
foreach ($rel in $filesToHash) {
    $full = Join-Path $OutputDir $rel
    if (Test-Path $full) {
        $hash = (Get-FileHash -Path $full -Algorithm SHA256).Hash.ToUpperInvariant()
        $manifestLines.Add("$hash  $rel")
    }
}
Set-Content -Path (Join-Path $OutputDir "SHA256SUMS.txt") -Value $manifestLines -Encoding UTF8

Write-Host ""
Write-Host "USB Installer Kit READY at: $OutputDir" -ForegroundColor Green
Write-Host "Copy the contents of '$OutputDir' onto your dedicated technician USB drive." -ForegroundColor White
