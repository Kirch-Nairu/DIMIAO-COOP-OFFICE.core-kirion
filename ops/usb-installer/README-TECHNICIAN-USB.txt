====================================================================
  DiCoPro MPC — Dedicated Technician USB Installer Kit
  Sovereign Offline-First Cooperative Core-Banking Server
====================================================================

FOLDER CONTENTS ON THIS USB DRIVE:
  Install-DiCoPro.bat       -> Double-click on the office PC to install or upgrade
  Uninstall-DiCoPro.bat     -> Removes Windows Service & binaries (PRESERVES DB & backups)
  Verify-Backup-Drill.bat   -> Runs a live encrypted .dcbackup restore drill
  payload\                  -> Self-contained .NET 10 + React SPA binaries (zero .NET install needed)
  prerequisites\            -> Optional: drop postgresql-16.x-windows-x64.exe here for 100% offline install
  SHA256SUMS.txt            -> Verified automatically by the installer before copying files

ON-SITE OFFICE INSTALLATION CHECKLIST (5–10 MINUTES):
  1. Plug this USB drive into the dedicated cooperative office Windows PC.
  2. Double-click Install-DiCoPro.bat and approve the Administrator (UAC) prompt.
  3. If PostgreSQL 16 is not yet installed, the installer will launch the bundled
     PostgreSQL 16 setup from prerequisites\ automatically (keep default port 5432).
  4. Enter the office LAN port (default 5080) and the PostgreSQL 'postgres' password.
  5. The installer automatically:
       - Verifies USB payload SHA-256 hashes
       - Creates least-privilege role 'dicopro_app' and database 'dicopro_mpc' (upgrade-safe)
       - Installs read-only binaries into C:\Program Files\DiCoProMPC\
       - Writes NTFS-hardened config & 32-byte AES-256-GCM key to C:\ProgramData\DiCoProMPC\.env
       - Registers Windows Service 'DiCoProMPC' + Private-LAN Firewall rule + Desktop shortcut
       - Opens the browser straight to First-Time Admin Bootstrap
  6. PRINT C:\ProgramData\DiCoProMPC\VAULT-RECOVERY-SHEET.txt, seal the backup encryption
     key in the cooperative office vault, and delete the plaintext .txt file.
  7. Create the Branch Head account, enable Offline Google Authenticator MFA, and complete
     the Progressive 6-Step Guided Office Setup Wizard.
  8. Run one encrypted backup from Backups & Setup, then double-click Verify-Backup-Drill.bat
     to prove disaster recovery on the live office server before handover.
====================================================================
