using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Npgsql;
using Xunit;

namespace DiCoPro.IntegrationTests.Infrastructure;

/// <summary>
/// Spins up a completely isolated, disposable PostgreSQL 16 database cluster in a temporary directory
/// using the local PostgreSQL 16 binaries (or an explicit DICOPRO_TEST_PG_CONNECTION override).
/// Enforces real PostgreSQL 16 ACID locking, CHECK constraints, and least-privilege dicopro_app REVOKE UPDATE/DELETE.
/// </summary>
public sealed class DisposablePostgresFixture : IAsyncLifetime
{
    private string? _tempDataDir;
    private string? _pgBinDir;
    private bool _ownsCluster;

    public int Port { get; private set; }
    public string MigrationConnectionString { get; private set; } = string.Empty;
    public string AppConnectionString { get; private set; } = string.Empty;
    public string AppRoleName { get; } = "dicopro_app";
    public string PgBinDir => _pgBinDir ?? ResolvePgBinDir();

    public async Task InitializeAsync()
    {
        var overrideConn = Environment.GetEnvironmentVariable("DICOPRO_TEST_PG_CONNECTION");
        if (!string.IsNullOrWhiteSpace(overrideConn))
        {
            MigrationConnectionString = overrideConn;
            AppConnectionString = Environment.GetEnvironmentVariable("DICOPRO_TEST_PG_APP_CONNECTION") ?? overrideConn;
            return;
        }

        _pgBinDir = ResolvePgBinDir();
        Port = ReserveLoopbackPort();
        _tempDataDir = Path.Combine(Path.GetTempPath(), $"dicopro-pg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDataDir);

        var pwFile = Path.Combine(_tempDataDir, "pw.txt");
        await File.WriteAllTextAsync(pwFile, "dicopro_test_mig_pw");
        var dataDir = Path.Combine(_tempDataDir, "data");

        RunProcess(
            Path.Combine(_pgBinDir, "initdb.exe"),
            $"-D \"{dataDir}\" -U dicopro_migrator --pwfile=\"{pwFile}\" --encoding=UTF8 --no-locale --auth=scram-sha-256");

        var confPath = Path.Combine(dataDir, "postgresql.conf");
        await File.AppendAllTextAsync(confPath, $"""

listen_addresses = '127.0.0.1'
port = {Port}
fsync = on
synchronous_commit = on
full_page_writes = on
timezone = 'Asia/Manila'
max_connections = 100
""");

        var logPath = Path.Combine(_tempDataDir, "postgres.log");
        RunProcessDetachedOutput(
            Path.Combine(_pgBinDir, "pg_ctl.exe"),
            $"-D \"{dataDir}\" -l \"{logPath}\" -w start",
            logPath);

        _ownsCluster = true;

        var adminConnStr = $"Host=127.0.0.1;Port={Port};Database=postgres;Username=dicopro_migrator;Password=dicopro_test_mig_pw";
        await using (var adminConn = new NpgsqlConnection(adminConnStr))
        {
            await adminConn.OpenAsync();
            await using (var roleCmd = adminConn.CreateCommand())
            {
                roleCmd.CommandText = "CREATE ROLE dicopro_app LOGIN PASSWORD 'dicopro_test_app_pw';";
                await roleCmd.ExecuteNonQueryAsync();
            }

            await using (var dbCreateCmd = adminConn.CreateCommand())
            {
                dbCreateCmd.CommandText = "CREATE DATABASE dicopro_test OWNER dicopro_migrator;";
                await dbCreateCmd.ExecuteNonQueryAsync();
            }
        }

        MigrationConnectionString = $"Host=127.0.0.1;Port={Port};Database=dicopro_test;Username=dicopro_migrator;Password=dicopro_test_mig_pw;Pooling=false";
        AppConnectionString = $"Host=127.0.0.1;Port={Port};Database=dicopro_test;Username=dicopro_app;Password=dicopro_test_app_pw;Pooling=true";

        await using var dbConn = new NpgsqlConnection(MigrationConnectionString);
        await dbConn.OpenAsync();
        await using var grantCmd = dbConn.CreateCommand();
        grantCmd.CommandText = "GRANT CONNECT ON DATABASE dicopro_test TO dicopro_app;";
        await grantCmd.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        if (_ownsCluster && _pgBinDir is not null && _tempDataDir is not null)
        {
            var dataDir = Path.Combine(_tempDataDir, "data");
            try
            {
                RunProcessDetachedOutput(Path.Combine(_pgBinDir, "pg_ctl.exe"), $"-D \"{dataDir}\" -m fast -w stop", null);
            }
            catch
            {
            }

            try
            {
                await Task.Delay(250);
                Directory.Delete(_tempDataDir, recursive: true);
            }
            catch
            {
            }
        }
    }

    private static string ResolvePgBinDir()
    {
        var configured = Environment.GetEnvironmentVariable("DICOPRO_PG_BIN_DIR");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(Path.Combine(configured, "initdb.exe")))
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
            if (File.Exists(Path.Combine(candidate, "initdb.exe")))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("PostgreSQL 16 binaries (initdb/pg_ctl) not found. Install PostgreSQL 16 or set DICOPRO_TEST_PG_CONNECTION.");
    }

    private static int ReserveLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static void RunProcessDetachedOutput(string fileName, string arguments, string? logPath)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                RedirectStandardOutput = false,
                RedirectStandardError = false,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        proc.Start();
        if (!proc.WaitForExit(30_000) || proc.ExitCode != 0)
        {
            var logText = logPath is not null && File.Exists(logPath) ? File.ReadAllText(logPath) : string.Empty;
            throw new InvalidOperationException($"Command failed ({proc.ExitCode}): {fileName} {arguments}\nLOG: {logText}");
        }
    }

    private static void RunProcess(string fileName, string arguments)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        proc.Start();
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        if (!proc.WaitForExit(30_000) || proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"Command failed ({proc.ExitCode}): {fileName} {arguments}\nSTDOUT: {stdout}\nSTDERR: {stderr}");
        }
    }
}
