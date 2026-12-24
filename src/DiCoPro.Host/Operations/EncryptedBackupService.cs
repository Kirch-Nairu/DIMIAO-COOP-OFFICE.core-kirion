using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using DiCoPro.Host.Infrastructure;
using Npgsql;

namespace DiCoPro.Host.Operations;

public sealed record EncryptedBackupResultDto(
    string BackupFilePath,
    string Sha256FilePath,
    string Sha256Hash,
    long EncryptedSizeBytes,
    DateTimeOffset CompletedAtUtc);

public sealed record BackupRestoreDrillResultDto(
    bool Verified,
    string BackupFilePath,
    string Sha256Hash,
    decimal RestoredTrialBalanceDiff,
    int RestoredMemberCount,
    string Summary);

public sealed class EncryptedBackupService(IConfiguration configuration, PostgresConnectionOptions pgOptions)
{
    private static readonly byte[] FileMagic = Encoding.ASCII.GetBytes("DCPBK1");

    public async Task<EncryptedBackupResultDto> CreateEncryptedBackupAsync(
        string? outputDirectory,
        string? passphraseOverride,
        CancellationToken cancellationToken)
    {
        var outDir = string.IsNullOrWhiteSpace(outputDirectory)
            ? (configuration["DICOPRO_BACKUP_DIR"] ?? Path.Combine(AppContext.BaseDirectory, "backups"))
            : outputDirectory;
        Directory.CreateDirectory(outDir);

        var passphrase = string.IsNullOrWhiteSpace(passphraseOverride)
            ? (configuration["DICOPRO_BACKUP_PASSPHRASE"] ?? "DiCoProLocalOfficeDefaultBackupKey-ChangeInProd!")
            : passphraseOverride;

        var connString = !string.IsNullOrWhiteSpace(pgOptions.MigrationConnectionString)
            ? pgOptions.MigrationConnectionString
            : pgOptions.AppConnectionString;
        var csb = new NpgsqlConnectionStringBuilder(connString);
        var pgBinDir = ResolvePgBinDir();

        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss");
        var tempDump = Path.Combine(outDir, $"dicopro-{stamp}-{Guid.NewGuid():N}.dump.tmp");
        var finalBackup = Path.Combine(outDir, $"dicopro-{stamp}.dcbackup");
        var tempEnc = finalBackup + ".tmp";
        var shaPath = finalBackup + ".sha256";

        try
        {
            await RunPgToolAsync(
                Path.Combine(pgBinDir, "pg_dump.exe"),
                $"-h \"{csb.Host}\" -p {csb.Port} -U \"{csb.Username}\" -Fc -f \"{tempDump}\" \"{csb.Database}\"",
                csb.Password ?? string.Empty,
                cancellationToken);

            var plainBytes = await File.ReadAllBytesAsync(tempDump, cancellationToken);
            var encryptedBytes = EncryptAes256Gcm(plainBytes, passphrase);
            await File.WriteAllBytesAsync(tempEnc, encryptedBytes, cancellationToken);
            File.Move(tempEnc, finalBackup, overwrite: true);

            var sha256 = Convert.ToHexString(SHA256.HashData(encryptedBytes)).ToLowerInvariant();
            await File.WriteAllTextAsync(shaPath, $"{sha256}  {Path.GetFileName(finalBackup)}\n", cancellationToken);

            // Optional secondary copy to removable USB directory if configured & mounted
            var usbDir = configuration["DICOPRO_BACKUP_USB_DIR"];
            if (!string.IsNullOrWhiteSpace(usbDir) && Directory.Exists(usbDir))
            {
                File.Copy(finalBackup, Path.Combine(usbDir, Path.GetFileName(finalBackup)), overwrite: true);
                File.Copy(shaPath, Path.Combine(usbDir, Path.GetFileName(shaPath)), overwrite: true);
            }

            return new EncryptedBackupResultDto(finalBackup, shaPath, sha256, encryptedBytes.LongLength, DateTimeOffset.UtcNow);
        }
        finally
        {
            TryDeleteFile(tempDump);
            TryDeleteFile(tempEnc);
        }
    }

    public async Task<BackupRestoreDrillResultDto> VerifyBackupRestoreDrillAsync(
        string backupFilePath,
        string? passphraseOverride,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(backupFilePath))
        {
            throw new FileNotFoundException("Encrypted backup file was not found.", backupFilePath);
        }

        var passphrase = string.IsNullOrWhiteSpace(passphraseOverride)
            ? (configuration["DICOPRO_BACKUP_PASSPHRASE"] ?? "DiCoProLocalOfficeDefaultBackupKey-ChangeInProd!")
            : passphraseOverride;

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

        var decryptedDump = DecryptAes256Gcm(encryptedBytes, passphrase);
        var tempDumpPath = Path.Combine(Path.GetTempPath(), $"dicopro-restore-{Guid.NewGuid():N}.dump");
        await File.WriteAllBytesAsync(tempDumpPath, decryptedDump, cancellationToken);

        var connString = !string.IsNullOrWhiteSpace(pgOptions.MigrationConnectionString)
            ? pgOptions.MigrationConnectionString
            : pgOptions.AppConnectionString;
        var csb = new NpgsqlConnectionStringBuilder(connString);
        var adminCsb = new NpgsqlConnectionStringBuilder(connString) { Database = "postgres", Pooling = false };
        var tempDbName = $"dicopro_drill_{Guid.NewGuid():N}"[..28].ToLowerInvariant();
        var pgBinDir = ResolvePgBinDir();

        try
        {
            await using (var adminConn = new NpgsqlConnection(adminCsb.ConnectionString))
            {
                await adminConn.OpenAsync(cancellationToken);
                await using var createCmd = adminConn.CreateCommand();
                createCmd.CommandText = $"CREATE DATABASE \"{tempDbName}\" OWNER \"{csb.Username}\";";
                await createCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await RunPgToolAsync(
                Path.Combine(pgBinDir, "pg_restore.exe"),
                $"--no-owner --no-privileges -h \"{csb.Host}\" -p {csb.Port} -U \"{csb.Username}\" -d \"{tempDbName}\" \"{tempDumpPath}\"",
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
                backupFilePath,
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

    public static byte[] EncryptAes256Gcm(byte[] plaintext, string passphrase)
    {
        var key = SHA256.HashData(Encoding.UTF8.GetBytes(passphrase));
        var nonce = RandomNumberGenerator.GetBytes(12);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];

        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, FileMagic);

        var output = new byte[FileMagic.Length + nonce.Length + tag.Length + ciphertext.Length];
        Buffer.BlockCopy(FileMagic, 0, output, 0, FileMagic.Length);
        Buffer.BlockCopy(nonce, 0, output, FileMagic.Length, nonce.Length);
        Buffer.BlockCopy(tag, 0, output, FileMagic.Length + nonce.Length, tag.Length);
        Buffer.BlockCopy(ciphertext, 0, output, FileMagic.Length + nonce.Length + tag.Length, ciphertext.Length);
        return output;
    }

    public static byte[] DecryptAes256Gcm(byte[] payload, string passphrase)
    {
        if (payload.Length < FileMagic.Length + 12 + 16)
        {
            throw new CryptographicException("Encrypted backup file is truncated or corrupt.");
        }

        if (!payload.AsSpan(0, FileMagic.Length).SequenceEqual(FileMagic))
        {
            throw new CryptographicException("Invalid DiCoPro encrypted backup header.");
        }

        var key = SHA256.HashData(Encoding.UTF8.GetBytes(passphrase));
        var nonce = payload.AsSpan(FileMagic.Length, 12);
        var tag = payload.AsSpan(FileMagic.Length + 12, 16);
        var ciphertext = payload.AsSpan(FileMagic.Length + 12 + 16);
        var plaintext = new byte[ciphertext.Length];

        using var aes = new AesGcm(key, 16);
        aes.Decrypt(nonce, ciphertext, tag, plaintext, FileMagic);
        return plaintext;
    }

    private string ResolvePgBinDir()
    {
        var configured = configuration["DICOPRO_PG_BIN_DIR"];
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(Path.Combine(configured, "pg_dump.exe")))
        {
            return configured;
        }

        foreach (var candidate in new[]
        {
            @"C:\Program Files\PostgreSQL\16\bin",
            @"C:\Program Files\PostgreSQL\17\bin",
            @"C:\Program Files\PostgreSQL\15\bin"
        })
        {
            if (File.Exists(Path.Combine(candidate, "pg_dump.exe")))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("PostgreSQL binaries (pg_dump/pg_restore) were not found. Set DICOPRO_PG_BIN_DIR.");
    }

    private static async Task RunPgToolAsync(string exePath, string arguments, string password, CancellationToken cancellationToken)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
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
            try
            {
                await using var scope = serviceProvider.CreateAsyncScope();
                var backupSvc = scope.ServiceProvider.GetRequiredService<EncryptedBackupService>();
                var result = await backupSvc.CreateEncryptedBackupAsync(null, null, stoppingToken);
                logger.LogInformation("Scheduled encrypted backup completed: {File} (SHA-256: {Hash})", result.BackupFilePath, result.Sha256Hash);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Scheduled encrypted backup failed.");
            }
        }
    }
}
