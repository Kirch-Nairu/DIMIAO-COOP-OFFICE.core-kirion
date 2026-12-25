using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DiCoPro.BuildingBlocks;
using DiCoPro.Host.Infrastructure;
using DiCoPro.Host.Operations;
using DiCoPro.Modules.AccountingGl;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.AuditPrivacy;
using DiCoPro.Modules.AuditPrivacy.Contracts;
using DiCoPro.Modules.CapitalDeposits;
using DiCoPro.Modules.CapitalDeposits.Contracts;
using DiCoPro.Modules.CommercialPatronage;
using DiCoPro.Modules.CommercialPatronage.Contracts;
using DiCoPro.Modules.Documents;
using DiCoPro.Modules.Lending;
using DiCoPro.Modules.Lending.Contracts;
using DiCoPro.Modules.Membership;
using DiCoPro.Modules.Membership.Contracts;
using DiCoPro.Modules.PlatformTenancy;
using DiCoPro.Modules.PlatformTenancy.Contracts;
using DiCoPro.Modules.PolicyRules;
using DiCoPro.Modules.PolicyRules.Contracts;
using DiCoPro.Modules.Treasury;
using DiCoPro.Modules.Treasury.Contracts;
using Npgsql;

// Load local .env file (e.g. C:\DiCoProMPC\.env under Windows Service) without overriding OS env vars
DotEnvLoader.LoadIfPresent();

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseWindowsService(options =>
{
    options.ServiceName = "DiCoProMPC";
});

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.AddSingleton(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var migConn =
        config["DICOPRO_DB_MIGRATION_CONNECTION"]
        ?? config.GetConnectionString("Migration")
        ?? string.Empty;
    var appConn =
        config["DICOPRO_DB_APP_CONNECTION"]
        ?? config.GetConnectionString("App")
        ?? migConn;
    var roleName = config["DICOPRO_DB_APP_ROLE"] ?? "dicopro_app";
    var autoMig = !string.Equals(config["DICOPRO_AUTO_MIGRATE"], "false", StringComparison.OrdinalIgnoreCase);

    return new PostgresConnectionOptions
    {
        MigrationConnectionString = migConn,
        AppConnectionString = appConn,
        AppRoleName = roleName,
        AutoMigrateOnStartup = autoMig
    };
});

builder.Services.AddSingleton<IBusinessClock, ManilaBusinessClock>();
builder.Services.AddScoped<IActorContext, ScopedActorContext>();
builder.Services.AddScoped<IDomainEventDispatcher, InProcessDomainEventDispatcher>();

builder.Services.AddSingleton(sp =>
{
    var opts = sp.GetRequiredService<PostgresConnectionOptions>();
    if (string.IsNullOrWhiteSpace(opts.AppConnectionString))
    {
        throw new InvalidOperationException("DICOPRO_DB_APP_CONNECTION is not configured.");
    }

    return new NpgsqlDataSourceBuilder(opts.AppConnectionString).Build();
});
builder.Services.AddScoped<IUnitOfWork, PostgresUnitOfWork>();
builder.Services.AddScoped<CutOffMigrationService>();
builder.Services.AddScoped<CapitalDebtOffsetService>();
builder.Services.AddScoped<CooperativeExportService>();
builder.Services.AddSingleton<EncryptedBackupService>();
builder.Services.AddHostedService<ScheduledBackupHostedService>();

IModuleInstaller[] moduleInstallers =
[
    new AuditPrivacyModuleInstaller(),
    new PlatformTenancyModuleInstaller(),
    new PolicyRulesModuleInstaller(),
    new AccountingGlModuleInstaller(),
    new TreasuryModuleInstaller(),
    new MembershipModuleInstaller(),
    new CapitalDepositsModuleInstaller(),
    new DocumentsModuleInstaller(),
    new LendingModuleInstaller(),
    new CommercialPatronageModuleInstaller()
];

builder.Services.AddSingleton<IReadOnlyList<IModuleInstaller>>(moduleInstallers);

foreach (var installer in moduleInstallers.OrderBy(m => m.MigrationOrder))
{
    installer.ConfigureServices(builder.Services, builder.Configuration);
}

var app = builder.Build();

// CLI Restore-Drill entrypoint: `DiCoPro.Host --verify-backup <path>`
var verifyIdx = Array.IndexOf(args, "--verify-backup");
if (verifyIdx >= 0 && verifyIdx + 1 < args.Length)
{
    var backupFile = args[verifyIdx + 1];
    var backupSvc = app.Services.GetRequiredService<EncryptedBackupService>();
    var drill = await backupSvc.VerifyCliBackupFileAsync(backupFile, CancellationToken.None);
    Console.WriteLine(drill.Summary);
    Environment.ExitCode = drill.Verified ? 0 : 1;
    return;
}

var pgOptions = app.Services.GetRequiredService<PostgresConnectionOptions>();
if (!Regex.IsMatch(pgOptions.AppRoleName, "^[a-zA-Z_][a-zA-Z0-9_]*$"))
{
    throw new InvalidOperationException($"Invalid PostgreSQL app role identifier '{pgOptions.AppRoleName}'.");
}

// Developer & Staging CLI entrypoint (`--dev-db-status`, `--dev-seed`, `--dev-stage-cutoff`, `--dev-reset --confirm-dev`)
if (DevCliCommands.IsDevCliInvocation(args))
{
    var skipAutoMigrate =
        args.Contains("--dev-reset", StringComparer.OrdinalIgnoreCase) ||
        args.Contains("--dev-db-status", StringComparer.OrdinalIgnoreCase);

    if (pgOptions.AutoMigrateOnStartup && !string.IsNullOrWhiteSpace(pgOptions.MigrationConnectionString) && !skipAutoMigrate)
    {
        await using var migConn = new NpgsqlConnection(pgOptions.MigrationConnectionString);
        await migConn.OpenAsync();
        foreach (var installer in moduleInstallers.OrderBy(m => m.MigrationOrder))
        {
            await installer.EnsureSchemaAsync(migConn, pgOptions.AppRoleName, CancellationToken.None);
        }
    }

    Environment.ExitCode = await DevCliCommands.ExecuteAsync(args, app.Services, app.Environment, moduleInstallers, pgOptions);
    return;
}

if (pgOptions.AutoMigrateOnStartup && !string.IsNullOrWhiteSpace(pgOptions.MigrationConnectionString))
{
    await using var migrationConnection = new NpgsqlConnection(pgOptions.MigrationConnectionString);
    await migrationConnection.OpenAsync();
    foreach (var installer in moduleInstallers.OrderBy(m => m.MigrationOrder))
    {
        await installer.EnsureSchemaAsync(migrationConnection, pgOptions.AppRoleName, CancellationToken.None);
    }
}

// Structured domain error mapping
app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (MfaChallengeRequiredException ex)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new { error = "MFA_REQUIRED", message = ex.Message });
    }
    catch (UnauthorizedAccessException ex)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new { error = "UNAUTHORIZED", message = ex.Message });
    }
    catch (ForbiddenOperationException ex)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new { error = "FORBIDDEN", message = ex.Message });
    }
    catch (NotFoundDomainException ex)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        await context.Response.WriteAsJsonAsync(new { error = "NOT_FOUND", message = ex.Message });
    }
    catch (ConflictOperationException ex)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = ex.Code, message = ex.Message });
    }
    catch (DomainRuleException ex)
    {
        context.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        await context.Response.WriteAsJsonAsync(new { error = ex.Code, message = ex.Message });
    }
});

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseMiddleware<SessionAndIdempotencyMiddleware>();

var api = app.MapGroup("/api/v1");

api.MapGet("/health", async (IBusinessClock clock, PostgresConnectionOptions dbOpts, IReadOnlyList<IModuleInstaller> modules) =>
{
    var databaseStatus = "UNCONFIGURED";
    if (!string.IsNullOrWhiteSpace(dbOpts.AppConnectionString))
    {
        try
        {
            await using var conn = new NpgsqlConnection(dbOpts.AppConnectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1";
            await cmd.ExecuteScalarAsync();
            databaseStatus = "UP";
        }
        catch
        {
            databaseStatus = "DOWN";
        }
    }

    return Results.Ok(new
    {
        status = databaseStatus == "DOWN" ? "DEGRADED" : "UP",
        application = "DiCoPro MPC Digital Cooperative Management System",
        businessDate = clock.BusinessDate.ToString("yyyy-MM-dd"),
        utcTimestamp = clock.UtcNow,
        database = databaseStatus,
        modules = modules.OrderBy(m => m.MigrationOrder).Select(m => new { m.ModuleName, m.SchemaName })
    });
});

foreach (var installer in moduleInstallers.OrderBy(m => m.MigrationOrder))
{
    installer.MapEndpoints(api);
}

// Server-authoritative MIGS evaluation combining Membership seminars, Capital CBU, and Lending delinquency
// Both /migs-advisory and legacy /migs ignore caller-supplied query params so MIGS cannot be spoofed.
async Task<IResult> EvaluateServerAuthoritativeMigsAsync(
    Guid id,
    IMembershipService membershipSvc,
    ICapitalDepositsService capitalSvc,
    ILendingService lendingSvc,
    IBusinessClock clock,
    CancellationToken ct)
{
    var cbu = await capitalSvc.GetMemberBalanceAsync(id, CapitalAccountTypes.Cbu, ct);
    var maxDpd = await lendingSvc.GetMemberMaxPastDueDaysAsync(id, clock.BusinessDate, ct);
    return Results.Ok(await membershipSvc.EvaluateMigsAdvisoryAsync(id, cbu, maxDpd, ct));
}

api.MapGet("/members/{id:guid}/migs-advisory", EvaluateServerAuthoritativeMigsAsync);
api.MapGet("/members/{id:guid}/migs", EvaluateServerAuthoritativeMigsAsync);

// Server-side SQL aggregate dashboard summary (never relies on truncated 200-row client lists)
api.MapGet("/dashboard/summary", async (
    IActorContext actorContext,
    IBusinessClock clock,
    IMembershipService membershipSvc,
    ITreasuryService treasurySvc,
    ICapitalDepositsService capitalSvc,
    ILendingService lendingSvc,
    ICommercialPatronageService commercialSvc,
    IPolicyRulesService policySvc,
    ISubledgerParityReportService paritySvc,
    CancellationToken ct) =>
{
    var actor = actorContext.RequireAuthenticated();
    var canViewFinance = actor.IsInRole(CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);
    var canViewTreasury = actor.IsInRole(CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);
    var canViewCapital = actor.IsInRole(CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);
    var canViewLending = actor.IsInRole(CooperativeRoles.LoanOfficer, CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);
    var canViewCommercial = actor.IsInRole(CooperativeRoles.SalesClerk, CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);
    var canViewPolicies = actor.IsInRole(CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);

    var members = await membershipSvc.GetDashboardStatsAsync(ct);
    var treasury = canViewTreasury ? await treasurySvc.GetDashboardStatsAsync(ct) : null;
    var capital = canViewCapital ? await capitalSvc.GetDashboardStatsAsync(ct) : null;
    var lending = canViewLending ? await lendingSvc.GetDashboardStatsAsync(clock.BusinessDate, ct) : null;
    var commercial = canViewCommercial ? await commercialSvc.GetDashboardStatsAsync(ct) : null;
    var pendingPolicies = canViewPolicies ? await policySvc.CountPendingPoliciesAsync(ct) : (int?)null;
    var parity = canViewFinance ? await paritySvc.GetFullParityReportAsync(ct) : null;

    return Results.Ok(new
    {
        businessDate = clock.BusinessDate.ToString("yyyy-MM-dd"),
        members,
        treasury,
        capital,
        lending,
        commercial,
        pendingPolicies,
        parity
    });
});

api.MapPost("/capital/debt-offset", async (CapitalDebtOffsetRequest req, CapitalDebtOffsetService svc, CancellationToken ct) =>
    Results.Created("/api/v1/capital/debt-offset", await svc.ExecuteCbuDebtOffsetAsync(req, ct)));

var exportsGroup = api.MapGroup("/exports");

exportsGroup.MapGet("/members.csv", async (CooperativeExportService svc, CancellationToken ct) =>
{
    var (fileName, bytes) = await svc.ExportMembersCsvAsync(ct);
    return Results.File(bytes, "text/csv; charset=utf-8", fileName);
});

exportsGroup.MapGet("/loans-aging.csv", async (CooperativeExportService svc, CancellationToken ct) =>
{
    var (fileName, bytes) = await svc.ExportLoansAgingCsvAsync(ct);
    return Results.File(bytes, "text/csv; charset=utf-8", fileName);
});

exportsGroup.MapGet("/capital-balances.csv", async (CooperativeExportService svc, CancellationToken ct) =>
{
    var (fileName, bytes) = await svc.ExportCapitalBalancesCsvAsync(ct);
    return Results.File(bytes, "text/csv; charset=utf-8", fileName);
});

exportsGroup.MapGet("/trial-balance.csv", async (DateOnly? asOfDate, CooperativeExportService svc, CancellationToken ct) =>
{
    var (fileName, bytes) = await svc.ExportTrialBalanceCsvAsync(asOfDate, ct);
    return Results.File(bytes, "text/csv; charset=utf-8", fileName);
});

exportsGroup.MapGet("/patronage.csv", async (int? fiscalYear, CooperativeExportService svc, CancellationToken ct) =>
{
    var (fileName, bytes) = await svc.ExportPatronageCsvAsync(fiscalYear, ct);
    return Results.File(bytes, "text/csv; charset=utf-8", fileName);
});

var migrationGroup = api.MapGroup("/migration");

migrationGroup.MapGet("/templates/{kind}", (string kind, IActorContext actorContext) =>
{
    actorContext.RequireAuthenticated();
    var (fileName, csv) = CutOffMigrationService.GetTemplateCsv(kind);
    return Results.File(System.Text.Encoding.UTF8.GetBytes(csv), "text/csv", fileName);
});

migrationGroup.MapPost("/validate", async (CutOffImportPayload payload, CutOffMigrationService svc, CancellationToken ct) =>
    Results.Ok(await svc.ValidateAsync(payload, ct)));

migrationGroup.MapPost("/pilot-import", async (CutOffImportPayload payload, CutOffMigrationService svc, CancellationToken ct) =>
    Results.Created("/api/v1/migration/pilot-import", await svc.ExecutePilotImportAsync(payload, ct)));

migrationGroup.MapPost("/pilot-signoff", async (PilotSignOffRequest req, CutOffMigrationService svc, CancellationToken ct) =>
    Results.Ok(await svc.SignOffPilotAsync(req.Notes, ct)));

migrationGroup.MapPost("/cutoff-import", async (CutOffImportPayload payload, CutOffMigrationService svc, CancellationToken ct) =>
    Results.Created("/api/v1/migration/cutoff-import", await svc.ExecuteFullCutOffImportAsync(payload, ct)));

migrationGroup.MapPost("/lock-opening-balances", async (LockOpeningBalancesRequest req, CutOffMigrationService svc, CancellationToken ct) =>
{
    var (office, parity) = await svc.LockOpeningBalancesAsync(req.BoardResolutionRef, req.Remarks ?? string.Empty, ct);
    return Results.Ok(new { office, parity });
});

var opsBackupGroup = api.MapGroup("/ops/backups");

opsBackupGroup.MapPost("/run", async (IActorContext actorContext, EncryptedBackupService backupSvc, IAuditPrivacyService auditSvc, CancellationToken ct) =>
{
    actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
    var result = await backupSvc.CreateEncryptedBackupAsync(ct);
    await auditSvc.RecordBackupRunAsync("MANUAL_AES256GCM", result.BackupFileName, result.Sha256Hash, false, "COMPLETED", $"Size: {result.EncryptedSizeBytes} bytes", ct);
    return Results.Created("/api/v1/ops/backups", result);
});

opsBackupGroup.MapPost("/verify", async (VerifyBackupRequest req, IActorContext actorContext, EncryptedBackupService backupSvc, IAuditPrivacyService auditSvc, CancellationToken ct) =>
{
    actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin, CooperativeRoles.AuditOversight);
    var drill = await backupSvc.VerifyContainedBackupRestoreDrillAsync(req.BackupFileName, ct);
    await auditSvc.RecordBackupRunAsync("RESTORE_DRILL", drill.BackupFileName, drill.Sha256Hash, drill.Verified, drill.Verified ? "VERIFIED" : "FAILED", drill.Summary, ct);
    return Results.Ok(drill);
});

app.MapFallbackToFile("index.html");

app.Run();

public sealed record PilotSignOffRequest(string Notes);
public sealed record LockOpeningBalancesRequest(string BoardResolutionRef, string? Remarks);
public sealed record VerifyBackupRequest(string BackupFileName);

public partial class Program;
