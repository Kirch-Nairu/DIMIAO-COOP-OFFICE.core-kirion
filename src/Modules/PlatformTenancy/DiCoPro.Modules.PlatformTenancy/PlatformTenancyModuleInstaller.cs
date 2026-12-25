using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.PlatformTenancy.Contracts;
using DiCoPro.Modules.PlatformTenancy.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DiCoPro.Modules.PlatformTenancy;

public sealed class PlatformTenancyModuleInstaller : IModuleInstaller
{
    public const string SessionCookieName = "dicopro_sid";

    public string ModuleName => "PlatformTenancy";
    public string SchemaName => "platform";
    public int MigrationOrder => 20;

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<PlatformTenancyService>();
        services.AddScoped<IPlatformTenancyService>(sp => sp.GetRequiredService<PlatformTenancyService>());
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var auth = endpoints.MapGroup("/auth");

        auth.MapGet("/status", async (PlatformTenancyService svc, CancellationToken ct) =>
            Results.Ok(new { initialized = await svc.HasAnyStaffUsersAsync(ct) }));

        auth.MapPost("/bootstrap-admin", async (BootstrapAdminRequest req, PlatformTenancyService svc, CancellationToken ct) =>
        {
            var user = await svc.BootstrapInitialAdminAsync(req.Username, req.FullName, req.Password, req.Role ?? CooperativeRoles.BranchHead, ct);
            return Results.Created($"/api/v1/platform/users/{user.Id}", user);
        });

        auth.MapPost("/login", async (LoginRequest req, HttpContext http, PlatformTenancyService svc, CancellationToken ct) =>
        {
            var result = await svc.LoginAsync(req.Username, req.Password, http.Connection.RemoteIpAddress?.ToString(), ct, req.TotpCode, req.RecoveryCode);
            http.Response.Cookies.Append(SessionCookieName, result.RawSessionToken, BuildSessionCookieOptions(http));
            return Results.Ok(new
            {
                result.Actor.UserId,
                result.Actor.Username,
                result.Actor.FullName,
                result.Actor.Role,
                result.MustChangePassword,
                result.MfaEnabled
            });
        });

        auth.MapPost("/change-password", async (ChangePasswordRequest req, PlatformTenancyService svc, CancellationToken ct) =>
        {
            await svc.ChangeOwnPasswordAsync(req.CurrentPassword, req.NewPassword, ct);
            return Results.NoContent();
        });

        auth.MapPost("/mfa/setup", async (SetupTotpRequest req, PlatformTenancyService svc, CancellationToken ct) =>
            Results.Ok(await svc.BeginTotpEnrollmentAsync(req.CurrentPassword, ct)));

        auth.MapPost("/mfa/verify", async (VerifyTotpRequest req, PlatformTenancyService svc, CancellationToken ct) =>
        {
            await svc.ConfirmTotpEnrollmentAsync(req.TotpCode, ct);
            return Results.NoContent();
        });

        auth.MapPost("/mfa/disable", async (DisableTotpRequest req, PlatformTenancyService svc, CancellationToken ct) =>
        {
            await svc.DisableTotpMfaAsync(req.CurrentPassword, req.TotpCode, req.RecoveryCode, ct);
            return Results.NoContent();
        });

        auth.MapPost("/logout", async (HttpContext http, PlatformTenancyService svc, CancellationToken ct) =>
        {
            await svc.LogoutAsync(ct);
            http.Response.Cookies.Delete(SessionCookieName, BuildSessionCookieOptions(http));
            return Results.NoContent();
        });

        auth.MapGet("/me", (IActorContext actorContext) =>
        {
            var actor = actorContext.RequireAuthenticated();
            return Results.Ok(new { actor.UserId, actor.Username, actor.FullName, actor.Role, actor.MustChangePassword, actor.MfaEnabled });
        });

        var platform = endpoints.MapGroup("/platform");

        platform.MapGet("/office", async (PlatformTenancyService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetOfficeProfileAsync(ct)));

        platform.MapPut("/onboarding/office-profile", async (SaveOfficeProfileRequest req, PlatformTenancyService svc, CancellationToken ct) =>
            Results.Ok(await svc.SaveOfficeProfileStepAsync(
                req.CooperativeName,
                req.BranchName,
                req.CdaRegistrationNo,
                req.Municipality,
                req.Province,
                req.FiscalYearStartMonth,
                req.MemberIdPrefix,
                req.MemberIdPadLength,
                req.MemberCapacity,
                req.SmallBranchOverrideEnabled,
                ct)));

        platform.MapPut("/onboarding/modules", async (SaveModulesRequest req, PlatformTenancyService svc, CancellationToken ct) =>
            Results.Ok(await svc.SaveEnabledModulesStepAsync(req.EnabledModules, ct)));

        platform.MapGet("/users", async (PlatformTenancyService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListStaffUsersAsync(ct)));

        platform.MapPost("/users", async (CreateStaffUserRequest req, PlatformTenancyService svc, CancellationToken ct) =>
        {
            var created = await svc.CreateStaffUserAsync(req.Username, req.FullName, req.Password, req.Role, ct);
            return Results.Created($"/api/v1/platform/users/{created.Id}", created);
        });

        platform.MapPut("/users/{id:guid}", async (Guid id, UpdateStaffUserRequest req, PlatformTenancyService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdateStaffUserAsync(id, req.FullName, req.Role, req.IsActive, ct)));

        platform.MapPost("/users/{id:guid}/unlock", async (Guid id, PlatformTenancyService svc, CancellationToken ct) =>
            Results.Ok(await svc.UnlockStaffUserAsync(id, ct)));

        platform.MapPost("/users/{id:guid}/reset-password", async (Guid id, ResetStaffPasswordRequest req, PlatformTenancyService svc, CancellationToken ct) =>
            Results.Ok(await svc.ResetStaffPasswordAsync(id, req.TemporaryPassword, ct)));

        platform.MapPost("/users/{id:guid}/reset-mfa", async (Guid id, ResetStaffMfaRequest req, PlatformTenancyService svc, CancellationToken ct) =>
            Results.Ok(await svc.AdminResetStaffMfaAsync(id, req.Reason, ct)));
    }

    public async Task EnsureSchemaAsync(NpgsqlConnection migrationConnection, string appRoleName, CancellationToken cancellationToken)
    {
        var sql = $"""
            CREATE SCHEMA IF NOT EXISTS platform;

            CREATE TABLE IF NOT EXISTS platform.office_profiles (
                id UUID PRIMARY KEY,
                cooperative_name TEXT NOT NULL,
                branch_name TEXT NOT NULL,
                cda_registration_no TEXT NOT NULL,
                municipality TEXT NOT NULL,
                province TEXT NOT NULL,
                fiscal_year_start_month INT NOT NULL CHECK (fiscal_year_start_month BETWEEN 1 AND 12),
                member_id_prefix TEXT NOT NULL,
                member_id_pad_length INT NOT NULL CHECK (member_id_pad_length BETWEEN 3 AND 8),
                member_capacity INT NOT NULL CHECK (member_capacity >= 100),
                onboarding_state TEXT NOT NULL,
                small_branch_override_enabled BOOLEAN NOT NULL DEFAULT FALSE,
                cut_off_date DATE NULL,
                cutoff_prepared_by_user_id UUID NULL,
                enabled_modules_jsonb JSONB NOT NULL,
                updated_at_utc TIMESTAMPTZ NOT NULL
            );

            ALTER TABLE platform.office_profiles ADD COLUMN IF NOT EXISTS cutoff_prepared_by_user_id UUID NULL;

            CREATE TABLE IF NOT EXISTS platform.staff_users (
                id UUID PRIMARY KEY,
                username TEXT NOT NULL UNIQUE,
                full_name TEXT NOT NULL,
                role TEXT NOT NULL,
                password_hash TEXT NOT NULL,
                is_active BOOLEAN NOT NULL DEFAULT TRUE,
                must_change_password BOOLEAN NOT NULL DEFAULT FALSE,
                failed_login_count INT NOT NULL DEFAULT 0,
                locked_until_utc TIMESTAMPTZ NULL,
                totp_enabled BOOLEAN NOT NULL DEFAULT FALSE,
                totp_secret_base32 TEXT NULL,
                totp_last_used_step BIGINT NULL,
                totp_recovery_hashes_jsonb JSONB NULL,
                created_at_utc TIMESTAMPTZ NOT NULL
            );

            ALTER TABLE platform.staff_users ADD COLUMN IF NOT EXISTS totp_enabled BOOLEAN NOT NULL DEFAULT FALSE;
            ALTER TABLE platform.staff_users ADD COLUMN IF NOT EXISTS totp_secret_base32 TEXT NULL;
            ALTER TABLE platform.staff_users ADD COLUMN IF NOT EXISTS totp_last_used_step BIGINT NULL;
            ALTER TABLE platform.staff_users ADD COLUMN IF NOT EXISTS totp_recovery_hashes_jsonb JSONB NULL;

            CREATE TABLE IF NOT EXISTS platform.sessions (
                id UUID PRIMARY KEY,
                token_hash TEXT NOT NULL UNIQUE,
                user_id UUID NOT NULL REFERENCES platform.staff_users(id),
                created_at_utc TIMESTAMPTZ NOT NULL,
                last_seen_at_utc TIMESTAMPTZ NOT NULL,
                expires_at_utc TIMESTAMPTZ NOT NULL,
                revoked_at_utc TIMESTAMPTZ NULL,
                client_ip TEXT NULL
            );

            CREATE INDEX IF NOT EXISTS ix_sessions_user ON platform.sessions (user_id);

            CREATE TABLE IF NOT EXISTS platform.idempotency_keys (
                idempotency_key TEXT NOT NULL,
                actor_user_id UUID NOT NULL REFERENCES platform.staff_users(id),
                endpoint TEXT NOT NULL,
                request_hash TEXT NOT NULL,
                status TEXT NOT NULL DEFAULT 'COMPLETED' CHECK (status IN ('IN_PROGRESS', 'COMPLETED')),
                response_status INT NULL,
                response_content_type TEXT NOT NULL DEFAULT 'application/json',
                response_body_text TEXT NULL,
                created_at_utc TIMESTAMPTZ NOT NULL,
                PRIMARY KEY (idempotency_key, actor_user_id, endpoint)
            );

            GRANT USAGE ON SCHEMA platform TO "{appRoleName}";
            GRANT SELECT, INSERT, UPDATE ON platform.office_profiles, platform.staff_users, platform.sessions TO "{appRoleName}";
            GRANT SELECT, INSERT, UPDATE, DELETE ON platform.idempotency_keys TO "{appRoleName}";
            REVOKE DELETE, TRUNCATE ON platform.office_profiles, platform.staff_users, platform.sessions FROM "{appRoleName}";
            REVOKE TRUNCATE ON platform.idempotency_keys FROM "{appRoleName}";
            """;

        await using var cmd = migrationConnection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static CookieOptions BuildSessionCookieOptions(HttpContext http) =>
        new()
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Secure = http.Request.IsHttps,
            Path = "/"
        };

    public sealed record BootstrapAdminRequest(string Username, string FullName, string Password, string? Role);
    public sealed record LoginRequest(string Username, string Password, string? TotpCode = null, string? RecoveryCode = null);
    public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
    public sealed record SetupTotpRequest(string CurrentPassword);
    public sealed record VerifyTotpRequest(string TotpCode);
    public sealed record DisableTotpRequest(string CurrentPassword, string? TotpCode = null, string? RecoveryCode = null);
    public sealed record CreateStaffUserRequest(string Username, string FullName, string Password, string Role);
    public sealed record UpdateStaffUserRequest(string FullName, string Role, bool IsActive);
    public sealed record ResetStaffPasswordRequest(string TemporaryPassword);
    public sealed record ResetStaffMfaRequest(string Reason);
    public sealed record SaveOfficeProfileRequest(
        string CooperativeName,
        string BranchName,
        string CdaRegistrationNo,
        string Municipality,
        string Province,
        int FiscalYearStartMonth,
        string MemberIdPrefix,
        int MemberIdPadLength,
        int MemberCapacity,
        bool? SmallBranchOverrideEnabled);
    public sealed record SaveModulesRequest(List<string> EnabledModules);
}
