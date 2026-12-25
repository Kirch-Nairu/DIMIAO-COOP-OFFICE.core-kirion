<#
.SYNOPSIS
One-Click Offline USB Installer for DiCoPro MPC Local Cooperative Server.
Installs self-contained binaries into C:\Program Files\DiCoProMPC and mutable config/backups into C:\ProgramData\DiCoProMPC.
Upgrade-safe: never drops an existing PostgreSQL database or overwrites an existing backup encryption key.
#>
param(
    [string]$UsbRoot = $PSScriptRoot,
    [string]$InstallDir = "C:\Program Files\DiCoProMPC",
    [string]$DataDir = "C:\ProgramData\DiCoProMPC",
    [string]$ServiceName = "DiCoProMPC",
    [string]$DatabaseName = "dicopro_mpc",
    [string]$AppRoleName = "dicopro_app"
)

$ErrorActionPreference = "Stop"

function Write-Step([string]$Step, [string]$Message) {
    Write-Host ""
    Write-Host "[$Step] $Message" -ForegroundColor Cyan
}

function ConvertFrom-SecurePlain([System.Security.SecureString]$Sec) {
    $bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($Sec)
    try {
        return [System.Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
    } finally {
        [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
    }
}

function New-RandomPassword([int]$ByteLength = 24) {
    $bytes = New-Object byte[] $ByteLength
    [System.Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
    # URL/connection-string safe Base64url characters (no ; = ' " spaces)
    return ([Convert]::ToBase64String($bytes) -replace '\+', 'A' -replace '/', 'B' -replace '=', '')
}

function New-Aes256Base64Key {
    $bytes = New-Object byte[] 32
    [System.Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
    return [Convert]::ToBase64String($bytes)
}

Write-Host "=================================================================" -ForegroundColor DarkCyan
Write-Host "  DiCoPro MPC — Dedicated Office Server Installer (Offline LAN)" -ForegroundColor White
Write-Host "  Binaries : $InstallDir" -ForegroundColor Gray
Write-Host "  Data/Env : $DataDir" -ForegroundColor Gray
Write-Host "=================================================================" -ForegroundColor DarkCyan

# Ensure elevated Administrator privileges
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "This installer must be run as Administrator. Double-click Install-DiCoPro.bat to elevate automatically."
}

$payloadDir = Join-Path $UsbRoot "payload"
if (-not (Test-Path (Join-Path $payloadDir "DiCoPro.Host.exe"))) {
    throw "Missing self-contained application payload at '$payloadDir\DiCoPro.Host.exe'. Run ops/usb-installer/Build-UsbKit.ps1 first to prepare this USB drive."
}

# Step 1: Verify payload integrity if SHA256SUMS.txt is present
$sumsPath = Join-Path $UsbRoot "SHA256SUMS.txt"
if (Test-Path $sumsPath) {
    Write-Step "1/6" "Verifying USB installer payload integrity (SHA-256)..."
    $lines = Get-Content -Path $sumsPath | Where-Object { $_.Trim() -ne "" }
    $checked = 0
    foreach ($line in $lines) {
        if ($line -match '^([A-Fa-f0-9]{64})\s+(.+)$') {
            $expected = $Matches[1].ToUpperInvariant()
            $rel = $Matches[2].Trim()
            $full = Join-Path $UsbRoot $rel
            if (-not (Test-Path $full)) {
                throw "USB integrity check failed: missing file '$rel'."
            }
            $actual = (Get-FileHash -Path $full -Algorithm SHA256).Hash.ToUpperInvariant()
            if ($actual -ne $expected) {
                throw "USB integrity check failed: SHA-256 mismatch for '$rel'."
            }
            $checked++
        }
    }
    Write-Host "  Verified $checked core files on USB cleanly." -ForegroundColor Green
} else {
    Write-Step "1/6" "Payload located at $payloadDir (no SHA256SUMS.txt manifest present)."
}

# Step 2: Check or launch offline PostgreSQL 16 prerequisite
Write-Step "2/6" "Checking PostgreSQL 16 installation..."
$pgBinDir = "C:\Program Files\PostgreSQL\16\bin"
$psqlExe = Join-Path $pgBinDir "psql.exe"
if (-not (Test-Path $psqlExe)) {
    $prereqDir = Join-Path $UsbRoot "prerequisites"
    $pgSetup = Get-ChildItem -Path $prereqDir -Filter "postgresql-16*.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($pgSetup) {
        Write-Host "  PostgreSQL 16 not found. Launching bundled offline installer: $($pgSetup.Name)" -ForegroundColor Yellow
        Write-Host "  IMPORTANT: Keep default port 5432 and remember the 'postgres' superuser password you enter." -ForegroundColor Yellow
        Start-Process -FilePath $pgSetup.FullName -Wait
    }
    if (-not (Test-Path $psqlExe)) {
        throw "PostgreSQL 16 is required at '$pgBinDir'. Install PostgreSQL 16 (or place postgresql-16-windows-x64.exe inside '$prereqDir') and re-run Install-DiCoPro.bat."
    }
}
Write-Host "  Found PostgreSQL 16 binaries at $pgBinDir" -ForegroundColor Green

# Step 3: Collect minimal office installation parameters
Write-Step "3/6" "Office Installation Settings"
$portInput = Read-Host "  Office LAN Port [Enter for default 5080]"
$lanPort = if ([string]::IsNullOrWhiteSpace($portInput)) { 5080 } else { [int]$portInput }
if ($lanPort -lt 1024 -or $lanPort -gt 65535) {
    throw "LAN Port must be between 1024 and 65535."
}

$pgPortInput = Read-Host "  PostgreSQL Local Port [Enter for default 5432]"
$pgPort = if ([string]::IsNullOrWhiteSpace($pgPortInput)) { 5432 } else { [int]$pgPortInput }

$usbBackupDir = (Read-Host "  Optional Secondary Backup Drive Path (e.g. D:\DiCoProBackups, or Enter to skip)").Trim()

$envFile = Join-Path $DataDir ".env"
$isUpgrade = Test-Path $envFile

if ($isUpgrade) {
    Write-Host "  Existing configuration detected at $envFile — UPGRADE MODE (preserving existing database credentials & backup encryption key)." -ForegroundColor Yellow
} else {
    $pgSecPwd = Read-Host "  Enter PostgreSQL 'postgres' superuser password" -AsSecureString
    $pgPassword = ConvertFrom-SecurePlain $pgSecPwd
    if ([string]::IsNullOrWhiteSpace($pgPassword)) {
        throw "PostgreSQL 'postgres' password is required to initialize the database."
    }

    Write-Step "4/6" "Provisioning least-privilege PostgreSQL database '$DatabaseName' & role '$AppRoleName'..."
    $appPassword = New-RandomPassword 24

    $env:PGPASSWORD = $pgPassword
    try {
        # Verify postgres connectivity first
        $pingOut = & $psqlExe -h 127.0.0.1 -p $pgPort -U postgres -d postgres -tAc "SELECT 1;" 2>&1
        if ($LASTEXITCODE -ne 0) {
            throw "Could not connect to PostgreSQL 16 on 127.0.0.1:$pgPort as 'postgres'. Check password and verify PostgreSQL service is running. Details: $pingOut"
        }

        # Create or update least-privilege dicopro_app role (idempotent; never drops data)
        $roleExists = (& $psqlExe -h 127.0.0.1 -p $pgPort -U postgres -d postgres -tAc "SELECT 1 FROM pg_roles WHERE rolname = '$AppRoleName';").Trim()
        if ($roleExists -eq "1") {
            & $psqlExe -h 127.0.0.1 -p $pgPort -U postgres -d postgres -c "ALTER ROLE $AppRoleName WITH LOGIN PASSWORD '$appPassword';" | Out-Null
            Write-Host "  Updated password for existing least-privilege role '$AppRoleName'." -ForegroundColor Green
        } else {
            & $psqlExe -h 127.0.0.1 -p $pgPort -U postgres -d postgres -c "CREATE ROLE $AppRoleName WITH LOGIN PASSWORD '$appPassword' NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT;" | Out-Null
            Write-Host "  Created least-privilege role '$AppRoleName'." -ForegroundColor Green
        }

        # Create dicopro_mpc database if missing (NEVER drops an existing database)
        $dbExists = (& $psqlExe -h 127.0.0.1 -p $pgPort -U postgres -d postgres -tAc "SELECT 1 FROM pg_database WHERE datname = '$DatabaseName';").Trim()
        if ($dbExists -ne "1") {
            & $psqlExe -h 127.0.0.1 -p $pgPort -U postgres -d postgres -c "CREATE DATABASE $DatabaseName OWNER postgres ENCODING 'UTF8';" | Out-Null
            Write-Host "  Created PostgreSQL database '$DatabaseName'." -ForegroundColor Green
        } else {
            Write-Host "  Preserved existing PostgreSQL database '$DatabaseName'." -ForegroundColor Yellow
        }

        & $psqlExe -h 127.0.0.1 -p $pgPort -U postgres -d $DatabaseName -c "GRANT CONNECT ON DATABASE $DatabaseName TO $AppRoleName;" | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "Failed granting CONNECT on '$DatabaseName' to '$AppRoleName'."
        }
    } finally {
        Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue
    }

    # Create ProgramData directories & hardened .env
    $backupDir = Join-Path $DataDir "backups"
    New-Item -ItemType Directory -Path $DataDir -Force | Out-Null
    New-Item -ItemType Directory -Path $backupDir -Force | Out-Null

    $backupKey = New-Aes256Base64Key
    $envContent = @"
# DiCoPro MPC Local Office Server Configuration (Generated $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
# Protected NTFS ACL: SYSTEM and Administrators ONLY.

DICOPRO_DB_MIGRATION_CONNECTION=Host=127.0.0.1;Port=$pgPort;Database=$DatabaseName;Username=postgres;Password=$pgPassword
DICOPRO_DB_APP_CONNECTION=Host=127.0.0.1;Port=$pgPort;Database=$DatabaseName;Username=$AppRoleName;Password=$appPassword
DICOPRO_DB_APP_ROLE=$AppRoleName

ASPNETCORE_URLS=http://0.0.0.0:$lanPort
ASPNETCORE_ENVIRONMENT=Production
DICOPRO_SESSION_IDLE_MINUTES=15

DICOPRO_BACKUP_LOCAL_DIR=$backupDir
DICOPRO_BACKUP_USB_DIR=$usbBackupDir
DICOPRO_BACKUP_SCHEDULE_PHT=17:30
DICOPRO_BACKUP_KEY_BASE64=$backupKey
DICOPRO_PG_BIN_DIR=$pgBinDir
"@
    Set-Content -Path $envFile -Value $envContent -Encoding UTF8

    # Restrict .env NTFS permissions strictly to SYSTEM + Administrators (strip standard Users)
    & icacls $envFile /inheritance:r /grant:r "SYSTEM:(F)" "Administrators:(F)" | Out-Null

    # Write printable Vault Recovery Sheet for Cooperative Branch Head
    $vaultSheet = Join-Path $DataDir "VAULT-RECOVERY-SHEET.txt"
    $sheetContent = @"
====================================================================
  DiCoPro MPC — CONFIDENTIAL BACKUP ENCRYPTION RECOVERY SHEET
  Generated : $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')
  Server    : $env:COMPUTERNAME
====================================================================

IMPORTANT:
Print this sheet, seal it inside the Cooperative Office Vault, and
delete this plaintext file from $vaultSheet afterward.
Without this AES-256-GCM key, encrypted .dcbackup archives CANNOT
be decrypted during disaster recovery.

DICOPRO_BACKUP_KEY_BASE64:
$backupKey

Install Folder : $InstallDir
Data / Backups : $backupDir
Database Name  : $DatabaseName (127.0.0.1:$pgPort)
LAN Port       : $lanPort
====================================================================
"@
    Set-Content -Path $vaultSheet -Value $sheetContent -Encoding UTF8
    & icacls $vaultSheet /inheritance:r /grant:r "SYSTEM:(F)" "Administrators:(F)" | Out-Null
    Write-Host "  Wrote hardened .env and Vault Recovery Sheet to $DataDir" -ForegroundColor Green
}

# Step 5: Install binaries into C:\Program Files\DiCoProMPC
Write-Step "5/6" "Installing self-contained application binaries to $InstallDir..."
if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
    Write-Host "  Stopping existing '$ServiceName' service before updating files..."
    Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
}

New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
& robocopy $payloadDir $InstallDir /MIR /NFL /NDL /NJH /NJS /NC /NS | Out-Null
if ($LASTEXITCODE -ge 8) {
    throw "Robocopy failed mirroring payload into $InstallDir (exit code $LASTEXITCODE)."
}

# Copy ops helper scripts inside InstallDir\ops\windows-service for restore drills & maintenance
$opsSrc = Join-Path $UsbRoot "ops"
if (Test-Path $opsSrc) {
    $opsDst = Join-Path $InstallDir "ops"
    & robocopy $opsSrc $opsDst /MIR /NFL /NDL /NJH /NJS /NC /NS | Out-Null
}
Write-Host "  Binaries installed cleanly into $InstallDir" -ForegroundColor Green

# Step 6: Register Windows Service, Private LAN Firewall Rule, Desktop Shortcut & Verify Health
Write-Step "6/6" "Registering Windows Service, Firewall Rule & Office Shortcut..."
$serviceInstaller = Join-Path $InstallDir "ops\windows-service\install-service.ps1"
if (Test-Path $serviceInstaller) {
    & $serviceInstaller -InstallDir $InstallDir -DataDir $DataDir -ServiceName $ServiceName -LanPort $lanPort
} else {
    $exePath = Join-Path $InstallDir "DiCoPro.Host.exe"
    if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
        sc.exe config $ServiceName binPath= "`"$exePath`" --urls http://0.0.0.0:$lanPort" start= auto DisplayName= "DiCoPro MPC Local Cooperative Server" | Out-Null
    } else {
        sc.exe create $ServiceName binPath= "`"$exePath`" --urls http://0.0.0.0:$lanPort" start= auto DisplayName= "DiCoPro MPC Local Cooperative Server" | Out-Null
    }
    sc.exe description $ServiceName "Standalone local office cooperative management, lending, and double-entry accounting server." | Out-Null
    sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/10000/restart/30000 | Out-Null
    $ruleName = "DiCoPro MPC Local Office LAN ($lanPort)"
    if (-not (Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue)) {
        New-NetFirewallRule -DisplayName $ruleName -Direction Inbound -Protocol TCP -LocalPort $lanPort -Action Allow -Profile Private | Out-Null
    }
    Start-Service -Name $ServiceName
}

# Create Public Desktop URL shortcut
$shortcutPath = Join-Path ([Environment]::GetFolderPath("CommonDesktopDirectory")) "DiCoPro MPC Office.url"
Set-Content -Path $shortcutPath -Value "[InternetShortcut]`r`nURL=http://localhost:$lanPort`r`n" -Encoding ASCII

# Wait up to 25 seconds for /api/v1/health to return 200 OK
$healthUrl = "http://127.0.0.1:$lanPort/api/v1/health"
$healthy = $false
for ($i = 0; $i -lt 25; $i++) {
    try {
        $resp = Invoke-RestMethod -Uri $healthUrl -TimeoutSec 2
        if ($resp.status -eq "ok") {
            $healthy = $true
            break
        }
    } catch {
        Start-Sleep -Seconds 1
    }
}

$lanIp = (Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
    Where-Object { $_.IPAddress -notlike "127.*" -and $_.IPAddress -notlike "169.254.*" -and $_.PrefixOrigin -ne "WellKnown" } |
    Select-Object -First 1 -ExpandProperty IPAddress)

Write-Host ""
Write-Host "=================================================================" -ForegroundColor Green
if ($healthy) {
    Write-Host "  INSTALLATION COMPLETE — DiCoPro MPC IS LIVE!" -ForegroundColor Green
} else {
    Write-Host "  SERVICE INSTALLED — Check Windows Event Viewer if slow to start" -ForegroundColor Yellow
}
Write-Host "  This Server URL : http://localhost:$lanPort" -ForegroundColor White
if ($lanIp) {
    Write-Host "  Office LAN URL  : http://${lanIp}:$lanPort" -ForegroundColor White
}
if (-not $isUpgrade) {
    Write-Host "  Vault Key Sheet : $DataDir\VAULT-RECOVERY-SHEET.txt (PRINT & SEAL IN VAULT!)" -ForegroundColor Yellow
}
Write-Host "=================================================================" -ForegroundColor Green

if ($healthy) {
    Start-Process "http://localhost:$lanPort"
}
