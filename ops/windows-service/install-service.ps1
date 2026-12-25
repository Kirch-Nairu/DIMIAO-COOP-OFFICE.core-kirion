<#
.SYNOPSIS
Installs the DiCoPro MPC standalone local office server as a Windows Service with automatic recovery and LAN firewall rules.
#>
param(
    [string]$InstallDir = "C:\Program Files\DiCoProMPC",
    [string]$DataDir = "C:\ProgramData\DiCoProMPC",
    [string]$ServiceName = "DiCoProMPC",
    [int]$LanPort = 5080
)

$ErrorActionPreference = "Stop"

$exePath = Join-Path $InstallDir "DiCoPro.Host.exe"
if (-not (Test-Path $exePath)) {
    throw "Published binary not found at $exePath. Run 'dotnet publish src/DiCoPro.Host/DiCoPro.Host.csproj -c Release -r win-x64 --self-contained true -o `"$InstallDir`"' first."
}

$envFile = Join-Path $DataDir ".env"
if (-not (Test-Path $envFile)) {
    $legacyEnv = Join-Path $InstallDir ".env"
    if (Test-Path $legacyEnv) {
        $envFile = $legacyEnv
    } else {
        throw "Missing environment configuration file at $envFile (or $legacyEnv). Run the USB installer or copy .env.example first."
    }
}

$envText = Get-Content -Path $envFile -Raw
if ($envText -notmatch "DICOPRO_DB_APP_CONNECTION=" -or $envText -notmatch "DICOPRO_BACKUP_KEY_BASE64=" -or $envText -match "CHANGE_ME") {
    throw "Incomplete or placeholder values detected in $envFile. Configure real PostgreSQL credentials and a 32-byte Base64 DICOPRO_BACKUP_KEY_BASE64 before installing."
}

if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
    Write-Host "Updating existing Windows Service '$ServiceName'..."
    Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
    sc.exe config $ServiceName binPath= "`"$exePath`" --urls http://0.0.0.0:$LanPort" start= auto DisplayName= "DiCoPro MPC Local Cooperative Server" | Out-Null
} else {
    Write-Host "Registering Windows Service '$ServiceName' -> $exePath (LAN Port $LanPort)..."
    sc.exe create $ServiceName binPath= "`"$exePath`" --urls http://0.0.0.0:$LanPort" start= auto DisplayName= "DiCoPro MPC Local Cooperative Server" | Out-Null
}

sc.exe description $ServiceName "Standalone local office cooperative management, lending, and double-entry accounting server." | Out-Null
sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/10000/restart/30000 | Out-Null

Write-Host "Opening local LAN firewall rule for TCP port $LanPort (Private profile only)..."
$ruleName = "DiCoPro MPC Local Office LAN ($LanPort)"
if (-not (Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue)) {
    New-NetFirewallRule -DisplayName $ruleName -Direction Inbound -Protocol TCP -LocalPort $LanPort -Action Allow -Profile Private | Out-Null
}

Start-Service -Name $ServiceName
Write-Host "Service '$ServiceName' started successfully on http://0.0.0.0:$LanPort"
