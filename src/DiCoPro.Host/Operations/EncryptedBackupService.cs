using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using DiCoPro.BuildingBlocks;
using DiCoPro.Host.Infrastructure;
using DiCoPro.Modules.AuditPrivacy.Contracts;
using Npgsql;

namespace DiCoPro.Host.Operations;

public sealed record EncryptedBackupResultDto(
    string BackupFileName,
    string BackupFilePath,
    string Sha256FilePath,
    string Sha256Hash,
    long EncryptedSizeBytes,
    DateTimeOffset CompletedAtUtc);

public sealed record BackupRestoreDrillResultDto(
    bool Verified,
    string BackupFileName,
    string Sha256Hash,
    decimal RestoredTrialBalanceDiff,
    int RestoredMemberCount,
    string Summary);

public sealed class EncryptedBackupService(IConfiguration configuration, PostgresConnectionOptions pgOptions)
{
    private static readonly byte[] RawKeyMagic = Encoding.ASCII.GetBytes("DCPBK2"); // Raw 32-byte key: magic(6) + nonce(12) + tag(16) + ciphertext
    private static readonly byte[] Pbkdf2Magic = Encoding.ASCII.GetBytes("DCPBK3"); // Salted PBKDF2-SHA512(210k): magic(6) + salt(16) + nonce(12) + tag(16) + ciphertext
    private const int Pbkdf2Iterations = 210_000;

    public string ResolveConfiguredBackupDirectory()
    {
        var configured = configuration["DICOPRO_BACKUP_LOCAL_DIR"] ?? configuration["DICOPRO_BACKUP_DIR"];
        if (string.IsNullOrWhiteSpace(configured))
        {
            throw new DomainRuleException("BACKUP_DIR_NOT_CONFIGURED", "DICOPRO_BACKUP_LOCAL_DIR must be configured before running backups.");
        }

        return Path.GetFullPath(configured.Trim());
    }

    public string ResolveSafeBackupFilePath(string backupFileName)
    {
        if (string.IsNullOrWhiteSpace(backupFileName))
        {
            throw new DomainRuleException("INVALID_BACKUP_FILENAME", "Backup file name is required.");
        }

        var trimmed = backupFileName.Trim();
        if (trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed.Contains('/') ||
            trimmed.Contains('\\') ||
            Path.IsPathRooted(trimmed) ||
            !trimmed.EndsWith(".dcbackup", StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainRuleException(
                "INVALID_BACKUP_FILENAME",
                "Backup file name must be a single .dcbackup filename inside the configured backup directory (path traversal is forbidden).");
        }

        var baseDir = ResolveConfiguredBackupDirectory();
        var fullBase = baseDir.EndsWith(Path.DirectorySeparatorChar) ? baseDir : baseDir + Path.DirectorySeparatorChar;
        var resolved = Path.GetFullPath(Path.Combine(baseDir, trimmed));
        if (!resolved.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainRuleException("INVALID_BACKUP_FILENAME", "Backup file path escapes configured backup directory.");
        }

        return resolved;
    }

    public async Task<EncryptedBackupResultDto> CreateEncryptedBackupAsync(CancellationToken cancellationToken)
    {
        var outDir = ResolveConfiguredBackupDirectory();
        Directory.CreateDirectory(outDir);

        var keyMaterial = ResolveConfiguredKeyMaterial();

        var connString = !string.IsNullOrWhiteSpace(pgOptions.MigrationConnectionString)
            ? pgOptions.MigrationConnectionString
            : pgOptions.AppConnectionString;
        var csb = new NpgsqlConnectionStringBuilder(connString);
        var pgDumpExe = ResolvePgToolPath("pg_dump");

        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss");
        var uniqueSuffix = Guid.NewGuid().ToString("N")[..6];
        var fileName = $"dicopro-{stamp}-{uniqueSuffix}.dcbackup";
        var tempDump = Path.Combine(outDir, $"dicopro-{stamp}-{Guid.NewGuid():N}.dump.tmp");
        var finalBackup = Path.Combine(outDir, fileName);
        var tempEnc = finalBackup + ".tmp";
        var shaPath = finalBackup + ".sha256";

        try
        {
            await RunPgToolAsync(
                pgDumpExe,
                ["-h", csb.Host ?? "127.0.0.1", "-p", csb.Port.ToString(), "-U", csb.Username ?? "dicopro_migrator", "-Fc", "-f", tempDump, csb.Database ?? "dicopro_mpc"],
                csb.Password ?? string.Empty,
                cancellationToken);

            var plainBytes = await File.ReadAllBytesAsync(tempDump, cancellationToken);
            var encryptedBytes = keyMaterial.IsRaw32ByteKey
                ? EncryptWithRawKey(plainBytes, keyMaterial.RawKey!)
                : EncryptWithPassphrasePbkdf2(plainBytes, keyMaterial.Passphrase!);

            await File.WriteAllBytesAsync(tempEnc, encryptedBytes, cancellationToken);
            File.Move(tempEnc, finalBackup, overwrite: true);

            var sha256 = Convert.ToHexString(SHA256.HashData(encryptedBytes)).ToLowerInvariant();
            await File.WriteAllTextAsync(shaPath, $"{sha256}  {fileName}\n", cancellationToken);

            var usbDir = configuration["DICOPRO_BACKUP_USB_DIR"];
            if (!string.IsNullOrWhiteSpace(usbDir) && Directory.Exists(usbDir))
            {
                File.Copy(finalBackup, Path.Combine(usbDir, fileName), overwrite: true);
                File.Copy(shaPath, Path.Combine(usbDir, Path.GetFileName(shaPath)), overwrite: true);
            }

            return new EncryptedBackupResultDto(fileName, finalBackup, shaPath, sha256, encryptedBytes.LongLength, DateTimeOffset.UtcNow);
        }
        finally
        {
            TryDeleteFile(tempDump);
            TryDeleteFile(tempEnc);
        }
    }

    public Task<BackupRestoreDrillResultDto> VerifyContainedBackupRestoreDrillAsync(string backupFileName, CancellationToken cancellationToken)
    {
        var safePath = ResolveSafeBackupFilePath(backupFileName);
        return VerifyBackupFileInternalAsync(safePath, cancellationToken);
    }

    public Task<BackupRestoreDrillResultDto> VerifyCliBackupFileAsync(string cliFilePath, CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(cliFilePath);
        return VerifyBackupFileInternalAsync(fullPath, cancellationToken);
    }

    private async Task<BackupRestoreDrillResultDto> VerifyBackupFileInternalAsync(string backupFilePath, CancellationToken cancellationToken)
    {
        if (!File.Exists(backupFilePath))
        {
            throw new NotFoundDomainException($"Encrypted backup archive '{Path.GetFileName(backupFilePath)}' was not found.");
        }

        var keyMaterial = ResolveConfiguredKeyMaterial();
        var encryptedBytes = await File.ReadAllBytesAsync(backupFilePath, cancellationToken);
        var actualHash = Convert.ToHexString(SHA256.HashData(encryptedBytes)).ToLowerInvariant();

        var shaPath = backupFilePath + ".sha256";
        if (File.Exists(shaPath))
        {
            var expectedLine = (await File.ReadAllTextAsync(shaPath, cancellationToken)).Trim();
            var expectedHash = expectedLine.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
            if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new CryptographicException($"Backup SHA-256 mismatch! Expected {expectedHash}, got {actualHash}.");
            }
        }

        var decryptedDump = DecryptArchive(encryptedBytes, keyMaterial);
        var tempDumpPath = Path.Combine(Path.GetTempPath(), $"dicopro-restore-{Guid.NewGuid():N}.dump");
        await File.WriteAllBytesAsync(tempDumpPath, decryptedDump, cancellationToken);

        var connString = !string.IsNullOrWhiteSpace(pgOptions.MigrationConnectionString)
            ? pgOptions.MigrationConnectionString
            : pgOptions.AppConnectionString;
        var csb = new NpgsqlConnectionStringBuilder(connString);
        var adminCsb = new NpgsqlConnectionStringBuilder(connString) { Database = "postgres", Pooling = false };
        var tempDbName = $"dicopro_drill_{Guid.NewGuid():N}"[..28].ToLowerInvariant();
        var pgRestoreExe = ResolvePgToolPath("pg_restore");

        try
        {
            await using (var adminConn = new NpgsqlConnection(adminCsb.ConnectionString))
            {
                await adminConn.OpenAsync(cancellationToken);
                await using var createCmd = adminConn.CreateCommand();
                var escapedOwner = (csb.Username ?? "dicopro_migrator").Replace("\"", "\"\"");
                createCmd.CommandText = $"CREATE DATABASE \"{tempDbName}\" OWNER \"{escapedOwner}\";";
                await createCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await RunPgToolAsync(
                pgRestoreExe,
                ["--no-owner", "--no-privileges", "-h", csb.Host ?? "127.0.0.1", "-p", csb.Port.ToString(), "-U", csb.Username ?? "dicopro_migrator", "-d", tempDbName, tempDumpPath],
                csb.Password ?? string.Empty,
                cancellationToken);

            var drillCsb = new NpgsqlConnectionStringBuilder(connString) { Database = tempDbName, Pooling = false };
            decimal tbDiff;
            int memberCount;
            await using (var drillConn = new NpgsqlConnection(drillCsb.ConnectionString))
            {
                await drillConn.OpenAsync(cancellationToken);
                await using (var tbCmd = drillConn.CreateCommand())
                {
                    tbCmd.CommandText = """
                        SELECT COALESCE(SUM(l.debit), 0) - COALESCE(SUM(l.credit), 0)
                        FROM accounting.journal_lines l
                        INNER JOIN accounting.journal_entries j ON j.id = l.journal_entry_id
                        WHERE j.status IN ('POSTED', 'REVERSED');
                        """;
                    tbDiff = Convert.ToDecimal(await tbCmd.ExecuteScalarAsync(cancellationToken));
                }

                await using (var memCmd = drillConn.CreateCommand())
                {
                    memCmd.CommandText = "SELECT COUNT(*) FROM membership.members;";
                    memberCount = Convert.ToInt32(await memCmd.ExecuteScalarAsync(cancellationToken));
                }
            }

            var verified = tbDiff == 0m;
            return new BackupRestoreDrillResultDto(
                verified,
                Path.GetFileName(backupFilePath),
                actualHash,
                tbDiff,
                memberCount,
                verified
                    ? $"Restore drill PASSED into disposable DB '{tempDbName}': TB Diff = {tbDiff:N2}, Members = {memberCount}."
                    : $"Restore drill FAILED: Restored Trial Balance Difference = {tbDiff:N2}.");
        }
        finally
        {
            TryDeleteFile(tempDumpPath);
            try
            {
                await using var adminConn = new NpgsqlConnection(adminCsb.ConnectionString);
                await adminConn.OpenAsync(cancellationToken);
                await using var dropCmd = adminConn.CreateCommand();
                dropCmd.CommandText = $"DROP DATABASE IF EXISTS \"{tempDbName}\" WITH (FORCE);";
                await dropCmd.ExecuteNonQueryAsync(cancellationToken);
            }
            catch
            {
                // best-effort cleanup of temp verification DB
            }
        }
    }

    public static byte[] EncryptWithRawKey(byte[] plaintext, byte[] key32Bytes)
    {
        if (key32Bytes.Length != 32)
        {
            throw new CryptographicException("AES-256-GCM raw key must be exactly 32 bytes.");
        }

        var nonce = RandomNumberGenerator.GetBytes(12);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];

        using var aes = new AesGcm(key32Bytes, 16);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, RawKeyMagic);

        var output = new byte[RawKeyMagic.Length + nonce.Length + tag.Length + ciphertext.Length];
        Buffer.BlockCopy(RawKeyMagic, 0, output, 0, RawKeyMagic.Length);
        Buffer.BlockCopy(nonce, 0, output, RawKeyMagic.Length, nonce.Length);
        Buffer.BlockCopy(tag, 0, output, RawKeyMagic.Length + nonce.Length, tag.Length);
        Buffer.BlockCopy(ciphertext, 0, output, RawKeyMagic.Length + nonce.Length + tag.Length, ciphertext.Length);
        return output;
    }

    public static byte[] EncryptWithPassphrasePbkdf2(byte[] plaintext, string passphrase)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var key = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, Pbkdf2Iterations, HashAlgorithmName.SHA512, 32);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];

        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, Pbkdf2Magic);

        var output = new byte[Pbkdf2Magic.Length + salt.Length + nonce.Length + tag.Length + ciphertext.Length];
        Buffer.BlockCopy(Pbkdf2Magic, 0, output, 0, Pbkdf2Magic.Length);
        Buffer.BlockCopy(salt, 0, output, Pbkdf2Magic.Length, salt.Length);
        Buffer.BlockCopy(nonce, 0, output, Pbkdf2Magic.Length + salt.Length, nonce.Length);
        Buffer.BlockCopy(tag, 0, output, Pbkdf2Magic.Length + salt.Length + nonce.Length, tag.Length);
        Buffer.BlockCopy(ciphertext, 0, output, Pbkdf2Magic.Length + salt.Length + nonce.Length + tag.Length, ciphertext.Length);
        return output;
    }

    public static byte[] DecryptWithRawKey(byte[] payload, byte[] key32Bytes)
    {
        if (payload.Length < RawKeyMagic.Length + 12 + 16 || !payload.AsSpan(0, RawKeyMagic.Length).SequenceEqual(RawKeyMagic))
        {
            throw new CryptographicException("Invalid DiCoPro DCPBK2 encrypted backup header.");
        }

        var nonce = payload.AsSpan(RawKeyMagic.Length, 12);
        var tag = payload.AsSpan(RawKeyMagic.Length + 12, 16);
        var ciphertext = payload.AsSpan(RawKeyMagic.Length + 12 + 16);
        var plaintext = new byte[ciphertext.Length];

        using var aes = new AesGcm(key32Bytes, 16);
        aes.Decrypt(nonce, ciphertext, tag, plaintext, RawKeyMagic);
        return plaintext;
    }

    public static byte[] DecryptWithPassphrasePbkdf2(byte[] payload, string passphrase)
    {
        if (payload.Length < Pbkdf2Magic.Length + 16 + 12 + 16 || !payload.AsSpan(0, Pbkdf2Magic.Length).SequenceEqual(Pbkdf2Magic))
        {
            throw new CryptographicException("Invalid DiCoPro DCPBK3 encrypted backup header.");
        }

        var salt = payload.AsSpan(Pbkdf2Magic.Length, 16);
        var nonce = payload.AsSpan(Pbkdf2Magic.Length + 16, 12);
        var tag = payload.AsSpan(Pbkdf2Magic.Length + 16 + 12, 16);
        var ciphertext = payload.AsSpan(Pbkdf2Magic.Length + 16 + 12 + 16);
        var key = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, Pbkdf2Iterations, HashAlgorithmName.SHA512, 32);
        var plaintext = new byte[ciphertext.Length];

        using var aes = new AesGcm(key, 16);
        aes.Decrypt(nonce, ciphertext, tag, plaintext, Pbkdf2Magic);
        return plaintext;
    }

    private static byte[] DecryptArchive(byte[] payload, BackupKeyMaterial keyMaterial)
    {
        if (payload.Length >= RawKeyMagic.Length && payload.AsSpan(0, RawKeyMagic.Length).SequenceEqual(RawKeyMagic))
        {
            if (!keyMaterial.IsRaw32ByteKey)
            {
                throw new CryptographicException("Archive requires DICOPRO_BACKUP_KEY_BASE64.");
            }

            return DecryptWithRawKey(payload, keyMaterial.RawKey!);
        }

        if (payload.Length >= Pbkdf2Magic.Length && payload.AsSpan(0, Pbkdf2Magic.Length).SequenceEqual(Pbkdf2Magic))
        {
            if (string.IsNullOrWhiteSpace(keyMaterial.Passphrase))
            {
                throw new CryptographicException("Archive requires DICOPRO_BACKUP_PASSPHRASE.");
            }

            return DecryptWithPassphrasePbkdf2(payload, keyMaterial.Passphrase);
        }

        throw new CryptographicException("Unrecognized or corrupt encrypted backup format.");
    }

    private BackupKeyMaterial ResolveConfiguredKeyMaterial()
    {
        var base64Key = configuration["DICOPRO_BACKUP_KEY_BASE64"]?.Trim();
        if (!string.IsNullOrWhiteSpace(base64Key))
        {
            if (base64Key.Contains("CHANGE_ME", StringComparison.OrdinalIgnoreCase))
            {
                throw new DomainRuleException("BACKUP_KEY_PLACEHOLDER", "DICOPRO_BACKUP_KEY_BASE64 still contains a placeholder value. Generate a real 32-byte Base64 key.");
            }

            byte[] raw;
            try
            {
                raw = Convert.FromBase64String(base64Key);
            }
            catch (FormatException)
            {
                throw new DomainRuleException("INVALID_BACKUP_KEY", "DICOPRO_BACKUP_KEY_BASE64 is not valid Base64.");
            }

            if (raw.Length != 32)
            {
                throw new DomainRuleException("INVALID_BACKUP_KEY", $"DICOPRO_BACKUP_KEY_BASE64 must decode to exactly 32 bytes (decoded {raw.Length} bytes).");
            }

            return new BackupKeyMaterial(true, raw, null);
        }

        var passphrase = configuration["DICOPRO_BACKUP_PASSPHRASE"]?.Trim();
        if (!string.IsNullOrWhiteSpace(passphrase) && passphrase.Length >= 16 && !passphrase.Contains("CHANGE_ME", StringComparison.OrdinalIgnoreCase))
        {
            return new BackupKeyMaterial(false, null, passphrase);
        }

        // Fail closed! Never silently fall back to a hardcoded public passphrase.
        throw new DomainRuleException(
            "BACKUP_KEY_MISSING",
            "Backup encryption key is not configured. Set DICOPRO_BACKUP_KEY_BASE64 (32-byte Base64 key) or a 16+ char DICOPRO_BACKUP_PASSPHRASE in environment/.env.");
    }

    private string ResolvePgToolPath(string toolBaseName)
    {
        var exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? $"{toolBaseName}.exe" : toolBaseName;
        var configured = configuration["DICOPRO_PG_BIN_DIR"];
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(Path.Combine(configured, exeName)))
        {
            return Path.Combine(configured, exeName);
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            foreach (var candidate in new[]
            {
                @"C:\Program Files\PostgreSQL\16\bin",
                @"C:\Program Files\PostgreSQL\17\bin",
                @"C:\Program Files\PostgreSQL\15\bin"
            })
            {
                var full = Path.Combine(candidate, exeName);
                if (File.Exists(full)) return full;
            }
        }
        else
        {
            return exeName; // resolve via PATH on Linux/macOS
        }

        throw new InvalidOperationException($"PostgreSQL binary '{exeName}' was not found. Set DICOPRO_PG_BIN_DIR.");
    }

    private static async Task RunPgToolAsync(string exePath, IReadOnlyList<string> args, string password, CancellationToken cancellationToken)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = exePath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        foreach (var arg in args)
        {
            proc.StartInfo.ArgumentList.Add(arg);
        }

        proc.StartInfo.Environment["PGPASSWORD"] = password;
        proc.Start();
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = proc.StandardError.ReadToEndAsync(cancellationToken);
        await proc.WaitForExitAsync(cancellationToken);
        var stderr = await stderrTask;
        _ = await stdoutTask;

        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"{Path.GetFileName(exePath)} failed (exit {proc.ExitCode}): {stderr}");
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
        }
    }

    private sealed record BackupKeyMaterial(bool IsRaw32ByteKey, byte[]? RawKey, string? Passphrase);
}

public sealed class ScheduledBackupHostedService(
    IServiceProvider serviceProvider,
    IConfiguration configuration,
    ILogger<ScheduledBackupHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var enabled = string.Equals(configuration["DICOPRO_SCHEDULED_BACKUPS_ENABLED"], "true", StringComparison.OrdinalIgnoreCase);
        if (!enabled)
        {
            return;
        }

        var intervalHours = int.TryParse(configuration["DICOPRO_BACKUP_INTERVAL_HOURS"], out var h) ? Math.Clamp(h, 1, 168) : 24;
        using var timer = new PeriodicTimer(TimeSpan.FromHours(intervalHours));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await using var scope = serviceProvider.CreateAsyncScope();
            var backupSvc = scope.ServiceProvider.GetRequiredService<EncryptedBackupService>();
            var auditSvc = scope.ServiceProvider.GetRequiredService<IAuditPrivacyService>();

            try
            {
                var result = await backupSvc.CreateEncryptedBackupAsync(stoppingToken);
                await auditSvc.RecordBackupRunAsync(
                    "SCHEDULED_AES256GCM",
                    result.BackupFileName,
                    result.Sha256Hash,
                    false,
                    "COMPLETED",
                    $"Scheduled encrypted backup ({result.EncryptedSizeBytes} bytes).",
                    stoppingToken);
                logger.LogInformation("Scheduled encrypted backup completed: {File} (SHA-256: {Hash})", result.BackupFileName, result.Sha256Hash);
            }
            catch (Exception ex)
            {
                try
                {
                    await auditSvc.RecordBackupRunAsync(
                        "SCHEDULED_AES256GCM",
                        "FAILED",
                        null,
                        false,
                        "FAILED",
                        ex.Message,
                        stoppingToken);
                }
                catch
                {
                    // avoid masking original backup failure
                }

                logger.LogError(ex, "Scheduled encrypted backup failed.");
            }
        }
    }
}
