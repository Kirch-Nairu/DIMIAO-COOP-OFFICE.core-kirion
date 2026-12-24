using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Npgsql;
using Xunit;

namespace DiCoPro.IntegrationTests.Infrastructure;

[CollectionDefinition("Postgres")]
public sealed class PostgresTestCollection : ICollectionFixture<DisposablePostgresFixture>;

public sealed record IsolatedTestDatabase(
    string DatabaseName,
    string MigrationConnectionString,
    string AppConnectionString,
    string AppRoleName,
    int Port,
    string PgBinDir);

/// <summary>
/// Spins up ONE completely isolated disposable PostgreSQL 16 cluster per test run and provisions
/// dedicated fresh databases per test class for instant, interference-free parallel-safe testing.
/// </summary>
public sealed class DisposablePostgresFixture : IAsyncLifetime
{
    private string? _tempDataDir;
    private string? _pgBinDir;
    private bool _ownsCluster;
    private string _adminConnStr = string.Empty;

    public int Port { get; private set; }
    public string AppRoleName { get; } = "dicopro_app";
    public string PgBinDir => _pgBinDir ?? ResolvePgBinDir();

    public async Task InitializeAsync()
    {
        var overrideConn = Environment.GetEnvironmentVariable("DICOPRO_TEST_PG_CONNECTION");
        if (!string.IsNullOrWhiteSpace(overrideConn))
        {
            _adminConnStr = overrideConn;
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
max_connections = 150
""");

        var logPath = Path.Combine(_tempDataDir, "postgres.log");
        RunProcessDetachedOutput(
            Path.Combine(_pgBinDir, "pg_ctl.exe"),
            $"-D \"{dataDir}\" -l \"{logPath}\" -w start",
            logPath);

        _ownsCluster = true;
        _adminConnStr = $"Host=127.0.0.1;Port={Port};Database=postgres;Username=dicopro_migrator;Password=dicopro_test_mig_pw;Pooling=false";

        await using var adminConn = new NpgsqlConnection(_adminConnStr);
        await adminConn.OpenAsync();
        await using var roleCmd = adminConn.CreateCommand();
        roleCmd.CommandText = "CREATE ROLE dicopro_app LOGIN PASSWORD 'dicopro_test_app_pw';";
        await roleCmd.ExecuteNonQueryAsync();
    }

    public async Task<IsolatedTestDatabase> CreateIsolatedDatabaseAsync(string prefix)
    {
        var dbName = $"dicopro_{prefix}_{Guid.NewGuid():N}"[..32].ToLowerInvariant();
        await using (var adminConn = new NpgsqlConnection(_adminConnStr))
        {
            await adminConn.OpenAsync();
            await using var cmd = adminConn.CreateCommand();
            cmd.CommandText = $"CREATE DATABASE \"{dbName}\" OWNER dicopro_migrator;";
            await cmd.ExecuteNonQueryAsync();
        }

        var migConn = $"Host=127.0.0.1;Port={Port};Database={dbName};Username=dicopro_migrator;Password=dicopro_test_mig_pw;Pooling=false";
        var appConn = $"Host=127.0.0.1;Port={Port};Database={dbName};Username=dicopro_app;Password=dicopro_test_app_pw;Pooling=true;Maximum Pool Size=25";

        await using (var dbConn = new NpgsqlConnection(migConn))
        {
            await dbConn.OpenAsync();
            await using var grantCmd = dbConn.CreateCommand();
            grantCmd.CommandText = $"GRANT CONNECT ON DATABASE \"{dbName}\" TO dicopro_app;";
            await grantCmd.ExecuteNonQueryAsync();
        }

        return new IsolatedTestDatabase(dbName, migConn, appConn, AppRoleName, Port, PgBinDir);
    }

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        if (_ownsCluster && _pgBinDir is not null && _tempDataDir is not null)
        {
            var dataDir = Path.Combine(_tempDataDir, "data");
            try
            {
                RunProcessDetachedOutput(Path.Combine(_pgBinDir, "pg_ctl.exe"), $"-D \"{dataDir}\" -m immediate -w stop", null);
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

        throw new InvalidOperationException("PostgreSQL 16 binaries (initdb/pg_ctl) not found.");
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
