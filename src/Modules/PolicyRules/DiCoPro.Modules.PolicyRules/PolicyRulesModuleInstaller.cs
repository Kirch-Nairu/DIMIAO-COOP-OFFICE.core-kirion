using System.Text.Json;
using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.PolicyRules.Contracts;
using DiCoPro.Modules.PolicyRules.Domain;
using DiCoPro.Modules.PolicyRules.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DiCoPro.Modules.PolicyRules;

public sealed class PolicyRulesModuleInstaller : IModuleInstaller
{
    public string ModuleName => "PolicyRules";
    public string SchemaName => "policy";
    public int MigrationOrder => 30;

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<PolicyRulesService>();
        services.AddScoped<IPolicyRulesService>(sp => sp.GetRequiredService<PolicyRulesService>());
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/policies");

        group.MapGet("/", async (string? domain, PolicyRulesService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListPoliciesAsync(domain, ct)));

        group.MapGet("/controlled-lists", async (PolicyRulesService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetControlledListsAsync(ct)));

        group.MapPost("/seed-baseline", async (SeedBaselineRequest req, PolicyRulesService svc, CancellationToken ct) =>
            Results.Created("/api/v1/policies", await svc.SeedDiCoProBaselineAsync(req.BoardResolutionRef, ct)));

        group.MapPost("/simulate", async (SimulatePolicyRequest req, IActorContext actorContext, IChartOfAccountsRoleLookup coaLookup, CancellationToken ct) =>
        {
            actorContext.RequireAuthenticated();
            var payloadJson = req.Payload.GetRawText();
            var activeRoles = await coaLookup.GetActiveSystemRolesAsync(ct);
            var result = PolicyDryRunSimulator.Simulate(req.PolicyDomain, payloadJson, activeRoles);
            return result.IsValid ? Results.Ok(result) : Results.UnprocessableEntity(result);
        });

        group.MapPost("/", async (CreatePolicyVersionRequest req, PolicyRulesService svc, CancellationToken ct) =>
        {
            var (version, dryRun) = await svc.CreateDraftPolicyAsync(
                req.PolicyDomain,
                req.PolicyKey,
                req.EffectiveFrom,
                req.BoardResolutionRef,
                req.Payload.GetRawText(),
                null,
                ct);
            return Results.Created($"/api/v1/policies/{version.Id}", new { version, dryRun });
        });

        group.MapPost("/{id:guid}/approve", async (Guid id, PolicyRulesService svc, CancellationToken ct) =>
            Results.Ok(await svc.ApprovePolicyVersionAsync(id, ct)));

        group.MapPost("/{id:guid}/reject", async (Guid id, RejectPolicyRequest? req, PolicyRulesService svc, CancellationToken ct) =>
            Results.Ok(await svc.RejectPolicyVersionAsync(id, req?.Reason, ct)));

        group.MapPost("/{id:guid}/rollback", async (Guid id, RollbackPolicyRequest req, PolicyRulesService svc, CancellationToken ct) =>
        {
            var (version, dryRun) = await svc.RollbackToVersionAsync(id, req.EffectiveFrom, req.BoardResolutionRef, ct);
            return Results.Created($"/api/v1/policies/{version.Id}", new { version, dryRun });
        });
    }

    public async Task EnsureSchemaAsync(NpgsqlConnection migrationConnection, string appRoleName, CancellationToken cancellationToken)
    {
        var sql = $"""
            CREATE SCHEMA IF NOT EXISTS policy;

            CREATE TABLE IF NOT EXISTS policy.policy_versions (
                id UUID PRIMARY KEY,
                policy_domain TEXT NOT NULL,
                policy_key TEXT NOT NULL,
                tier TEXT NOT NULL CHECK (tier IN ('TIER_1_OPERATIONAL', 'TIER_2_FINANCIAL')),
                version_no INT NOT NULL CHECK (version_no >= 1),
                effective_from DATE NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('DRAFT', 'PENDING_APPROVAL', 'ACTIVE', 'SUPERSEDED', 'REJECTED')),
                board_resolution_ref TEXT NULL,
                prepared_by_user_id UUID NOT NULL,
                approved_by_user_id UUID NULL,
                small_branch_override_used BOOLEAN NOT NULL DEFAULT FALSE,
                dry_run_passed_at_utc TIMESTAMPTZ NULL,
                rollback_from_version_id UUID NULL REFERENCES policy.policy_versions(id),
                payload_jsonb JSONB NOT NULL,
                created_at_utc TIMESTAMPTZ NOT NULL,
                UNIQUE (policy_domain, policy_key, version_no),
                CONSTRAINT ck_tier2_board_res CHECK (
                    tier = 'TIER_1_OPERATIONAL'
                    OR status <> 'ACTIVE'
                    OR (board_resolution_ref IS NOT NULL AND length(trim(board_resolution_ref)) > 0)
                ),
                CONSTRAINT ck_tier2_dual_control CHECK (
                    tier = 'TIER_1_OPERATIONAL'
                    OR status <> 'ACTIVE'
                    OR small_branch_override_used = TRUE
                    OR (approved_by_user_id IS NOT NULL AND approved_by_user_id <> prepared_by_user_id)
                )
            );

            ALTER TABLE policy.policy_versions DROP CONSTRAINT IF EXISTS policy_versions_status_check;
            ALTER TABLE policy.policy_versions ADD CONSTRAINT policy_versions_status_check CHECK (status IN ('DRAFT', 'PENDING_APPROVAL', 'ACTIVE', 'SUPERSEDED', 'REJECTED'));

            CREATE INDEX IF NOT EXISTS ix_policy_active_lookup
                ON policy.policy_versions (policy_domain, policy_key, status, effective_from DESC);

            GRANT USAGE ON SCHEMA policy TO "{appRoleName}";
            GRANT SELECT, INSERT, UPDATE ON policy.policy_versions TO "{appRoleName}";
            REVOKE DELETE, TRUNCATE ON policy.policy_versions FROM "{appRoleName}";
            """;

        await using var cmd = migrationConnection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public sealed record SeedBaselineRequest(string BoardResolutionRef);
    public sealed record SimulatePolicyRequest(string PolicyDomain, JsonElement Payload);
    public sealed record CreatePolicyVersionRequest(string PolicyDomain, string PolicyKey, DateOnly EffectiveFrom, string? BoardResolutionRef, JsonElement Payload);
    public sealed record RejectPolicyRequest(string? Reason);
    public sealed record RollbackPolicyRequest(DateOnly EffectiveFrom, string BoardResolutionRef);
}
