using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AuditPrivacy.Contracts;
using DiCoPro.Modules.AuditPrivacy.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DiCoPro.Modules.AuditPrivacy;

public sealed class AuditPrivacyModuleInstaller : IModuleInstaller
{
    public string ModuleName => "AuditPrivacy";
    public string SchemaName => "audit";
    public int MigrationOrder => 10;

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<IAuditPrivacyService, AuditPrivacyService>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/audit");

        group.MapGet("/events", async (int? limit, IAuditPrivacyService service, CancellationToken ct) =>
            Results.Ok(await service.GetRecentAuditEventsAsync(limit ?? 100, ct)));

        group.MapGet("/pii-access", async (int? limit, IAuditPrivacyService service, CancellationToken ct) =>
            Results.Ok(await service.GetRecentPiiAccessLogsAsync(limit ?? 100, ct)));

        group.MapGet("/backups", async (int? limit, IAuditPrivacyService service, CancellationToken ct) =>
            Results.Ok(await service.GetRecentBackupRunsAsync(limit ?? 50, ct)));
    }

    public async Task EnsureSchemaAsync(NpgsqlConnection migrationConnection, string appRoleName, CancellationToken cancellationToken)
    {
        var sql = $"""
            CREATE SCHEMA IF NOT EXISTS audit;

            CREATE TABLE IF NOT EXISTS audit.audit_events (
                id UUID PRIMARY KEY,
                occurred_at_utc TIMESTAMPTZ NOT NULL,
                business_date DATE NOT NULL,
                module_name TEXT NOT NULL,
                action_name TEXT NOT NULL,
                actor_user_id UUID NULL,
                actor_username TEXT NOT NULL,
                actor_role TEXT NOT NULL,
                entity_type TEXT NOT NULL,
                entity_id TEXT NOT NULL,
                reference_no TEXT NULL,
                board_resolution_ref TEXT NULL,
                override_used BOOLEAN NOT NULL DEFAULT FALSE,
                summary TEXT NOT NULL,
                before_jsonb JSONB NULL,
                after_jsonb JSONB NULL
            );

            CREATE INDEX IF NOT EXISTS ix_audit_events_occurred ON audit.audit_events (occurred_at_utc DESC);
            CREATE INDEX IF NOT EXISTS ix_audit_events_entity ON audit.audit_events (entity_type, entity_id);

            CREATE TABLE IF NOT EXISTS audit.pii_access_logs (
                id UUID PRIMARY KEY,
                occurred_at_utc TIMESTAMPTZ NOT NULL,
                actor_user_id UUID NOT NULL,
                actor_username TEXT NOT NULL,
                actor_role TEXT NOT NULL,
                access_scope TEXT NOT NULL,
                member_id UUID NULL,
                reason TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS ix_pii_access_occurred ON audit.pii_access_logs (occurred_at_utc DESC);

            CREATE TABLE IF NOT EXISTS audit.backup_runs (
                id UUID PRIMARY KEY,
                started_at_utc TIMESTAMPTZ NOT NULL,
                completed_at_utc TIMESTAMPTZ NULL,
                backup_type TEXT NOT NULL,
                file_path TEXT NOT NULL,
                sha256_hash TEXT NULL,
                verified BOOLEAN NOT NULL DEFAULT FALSE,
                status TEXT NOT NULL,
                notes TEXT NULL
            );

            GRANT USAGE ON SCHEMA audit TO "{appRoleName}";
            GRANT SELECT, INSERT ON audit.audit_events, audit.pii_access_logs, audit.backup_runs TO "{appRoleName}";
            REVOKE UPDATE, DELETE, TRUNCATE ON audit.audit_events, audit.pii_access_logs, audit.backup_runs FROM "{appRoleName}";
            """;

        await using var cmd = migrationConnection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}
