using System.Text.Json;
using System.Text.Json.Serialization;
using DiCoPro.BuildingBlocks;
using DiCoPro.Host.Infrastructure;
using DiCoPro.Modules.AccountingGl;
using DiCoPro.Modules.AuditPrivacy;
using DiCoPro.Modules.CapitalDeposits;
using DiCoPro.Modules.CommercialPatronage;
using DiCoPro.Modules.Documents;
using DiCoPro.Modules.Lending;
using DiCoPro.Modules.Membership;
using DiCoPro.Modules.PlatformTenancy;
using DiCoPro.Modules.PolicyRules;
using DiCoPro.Modules.Treasury;
using Npgsql;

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

var pgOptions = app.Services.GetRequiredService<PostgresConnectionOptions>();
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

app.MapFallbackToFile("index.html");

app.Run();

public partial class Program;
