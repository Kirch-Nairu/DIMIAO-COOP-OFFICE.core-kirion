using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.Membership.Contracts;
using DiCoPro.Modules.Membership.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DiCoPro.Modules.Membership;

public sealed class MembershipModuleInstaller : IModuleInstaller
{
    public string ModuleName => "Membership";
    public string SchemaName => "membership";
    public int MigrationOrder => 60;

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<MembershipService>();
        services.AddScoped<IMembershipService>(sp => sp.GetRequiredService<MembershipService>());
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/members");

        group.MapGet("", async (HttpContext http, string? search, string? status, int? limit, int? page, int? pageSize, MembershipService svc, CancellationToken ct) =>
        {
            var resolvedPage = Math.Max(1, page ?? 1);
            var resolvedSize = pageSize.HasValue ? Math.Clamp(pageSize.Value, 1, 1000) : Math.Clamp(limit ?? 200, 1, 2000);
            var (items, totalCount) = await svc.ListMembersPagedAsync(search, status, resolvedPage, resolvedSize, ct);
            http.Response.Headers["X-Total-Count"] = totalCount.ToString();
            http.Response.Headers["X-Page"] = resolvedPage.ToString();
            http.Response.Headers["X-Page-Size"] = resolvedSize.ToString();
            return Results.Ok(items);
        });

        group.MapPost("", async (RegisterMemberCommand cmd, MembershipService svc, CancellationToken ct) =>
        {
            var created = await svc.RegisterMemberAsync(cmd, ct);
            return Results.Created($"/api/v1/members/{created.Id}", created);
        });

        group.MapPut("/{id:guid}", async (Guid id, UpdateMemberCommand cmd, MembershipService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdateMemberAsync(id, cmd, ct)));

        // Common view ALWAYS returns masked personal/demographic/agri fields while full names remain readable
        group.MapGet("/{id:guid}", async (Guid id, MembershipService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetMemberProfileAsync(id, includeUnmaskedPii: false, piiAccessReason: null, ct)));

        // Password-confirmed RA 10173 PII reveal endpoint available to any active authenticated staff member
        group.MapPost("/{id:guid}/reveal-pii", async (Guid id, RevealPiiRequest req, MembershipService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetMemberProfileAsync(id, includeUnmaskedPii: true, req.Reason, ct, req.Password)));

        group.MapGet("/{id:guid}/seminars", async (Guid id, MembershipService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListMemberSeminarsAsync(id, ct)));

        group.MapPost("/{id:guid}/seminars", async (Guid id, RecordSeminarRequest req, MembershipService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Created($"/api/v1/members/{id}/seminars", await svc.RecordSeminarAsync(
                id, req.SeminarTitle, req.SeminarCategory, req.SeminarDate ?? clock.BusinessDate, req.Hours, req.Venue, ct,
                req.DateTo, req.Organizer, req.CertificateIssued ?? false, req.CertificateRef, req.Remarks)));

        group.MapGet("/{id:guid}/activities", async (Guid id, MembershipService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListMemberActivitiesAsync(id, ct)));

        group.MapPost("/{id:guid}/activities", async (Guid id, RecordActivityRequest req, MembershipService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Created($"/api/v1/members/{id}/activities", await svc.RecordActivityAsync(
                id, req.ActivityDate ?? clock.BusinessDate, req.ActivityType, req.Description, ct,
                req.RoleParticipation, req.HoursQuantity, req.OrganizerUnit, req.EvidenceRef, req.Remarks)));
    }

    public async Task EnsureSchemaAsync(NpgsqlConnection migrationConnection, string appRoleName, CancellationToken cancellationToken)
    {
        var sql = $"""
            CREATE SCHEMA IF NOT EXISTS membership;
            CREATE SEQUENCE IF NOT EXISTS membership.member_code_seq START 1;

            CREATE TABLE IF NOT EXISTS membership.members (
                id UUID PRIMARY KEY,
                member_code TEXT NOT NULL UNIQUE,
                first_name TEXT NOT NULL,
                middle_name TEXT NULL,
                last_name TEXT NOT NULL,
                suffix TEXT NULL,
                membership_type TEXT NOT NULL CHECK (membership_type IN ('REGULAR', 'ASSOCIATE')),
                membership_status TEXT NOT NULL CHECK (membership_status IN ('ACTIVE', 'INACTIVE', 'SUSPENDED', 'WITHDRAWN', 'DECEASED')),
                date_joined DATE NOT NULL,
                birthdate DATE NULL,
                sex TEXT NULL,
                civil_status TEXT NULL,
                address TEXT NULL,
                municipality TEXT NULL,
                province TEXT NULL,
                contact_number TEXT NULL,
                email TEXT NULL,
                ncfrs_registered BOOLEAN NOT NULL DEFAULT FALSE,
                ncfrs_number TEXT NULL,
                is_coconut_farmer BOOLEAN NOT NULL DEFAULT FALSE,
                is_rice_farmer BOOLEAN NOT NULL DEFAULT FALSE,
                farm_area_hectares NUMERIC(10,2) NULL,
                farm_location TEXT NULL,
                emergency_contact TEXT NULL,
                emergency_contact_no TEXT NULL,
                occupation TEXT NULL,
                spouse_next_of_kin TEXT NULL,
                remarks TEXT NULL,
                created_at_utc TIMESTAMPTZ NOT NULL,
                updated_at_utc TIMESTAMPTZ NOT NULL
            );

            ALTER TABLE membership.members ADD COLUMN IF NOT EXISTS remarks TEXT NULL;

            CREATE INDEX IF NOT EXISTS ix_members_status ON membership.members (membership_status);
            CREATE INDEX IF NOT EXISTS ix_members_name ON membership.members (last_name, first_name);

            CREATE TABLE IF NOT EXISTS membership.seminars_trainings (
                id UUID PRIMARY KEY,
                member_id UUID NOT NULL REFERENCES membership.members(id),
                seminar_title TEXT NOT NULL,
                seminar_category TEXT NOT NULL,
                seminar_date DATE NOT NULL,
                date_to DATE NULL,
                hours NUMERIC(6,2) NOT NULL DEFAULT 0,
                venue TEXT NULL,
                organizer TEXT NULL,
                certificate_issued BOOLEAN NOT NULL DEFAULT FALSE,
                certificate_ref TEXT NULL,
                remarks TEXT NULL,
                recorded_by_user_id UUID NOT NULL,
                recorded_at_utc TIMESTAMPTZ NOT NULL
            );

            ALTER TABLE membership.seminars_trainings ADD COLUMN IF NOT EXISTS date_to DATE NULL;
            ALTER TABLE membership.seminars_trainings ADD COLUMN IF NOT EXISTS organizer TEXT NULL;
            ALTER TABLE membership.seminars_trainings ADD COLUMN IF NOT EXISTS certificate_issued BOOLEAN NOT NULL DEFAULT FALSE;
            ALTER TABLE membership.seminars_trainings ADD COLUMN IF NOT EXISTS certificate_ref TEXT NULL;
            ALTER TABLE membership.seminars_trainings ADD COLUMN IF NOT EXISTS remarks TEXT NULL;

            CREATE TABLE IF NOT EXISTS membership.member_activities (
                id UUID PRIMARY KEY,
                member_id UUID NOT NULL REFERENCES membership.members(id),
                activity_date DATE NOT NULL,
                activity_type TEXT NOT NULL,
                description TEXT NOT NULL,
                role_participation TEXT NULL,
                hours_quantity NUMERIC(8,2) NULL,
                organizer_unit TEXT NULL,
                evidence_ref TEXT NULL,
                remarks TEXT NULL,
                recorded_by_user_id UUID NOT NULL,
                recorded_at_utc TIMESTAMPTZ NOT NULL
            );

            ALTER TABLE membership.member_activities ADD COLUMN IF NOT EXISTS role_participation TEXT NULL;
            ALTER TABLE membership.member_activities ADD COLUMN IF NOT EXISTS hours_quantity NUMERIC(8,2) NULL;
            ALTER TABLE membership.member_activities ADD COLUMN IF NOT EXISTS organizer_unit TEXT NULL;
            ALTER TABLE membership.member_activities ADD COLUMN IF NOT EXISTS evidence_ref TEXT NULL;
            ALTER TABLE membership.member_activities ADD COLUMN IF NOT EXISTS remarks TEXT NULL;

            GRANT USAGE ON SCHEMA membership TO "{appRoleName}";
            GRANT USAGE, SELECT, UPDATE ON SEQUENCE membership.member_code_seq TO "{appRoleName}";
            GRANT SELECT, INSERT, UPDATE ON membership.members TO "{appRoleName}";
            GRANT SELECT, INSERT ON membership.seminars_trainings, membership.member_activities TO "{appRoleName}";
            REVOKE DELETE, TRUNCATE ON membership.members, membership.seminars_trainings, membership.member_activities FROM "{appRoleName}";
            """;

        await using var cmd = migrationConnection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public sealed record RevealPiiRequest(string Reason, string Password);
    public sealed record RecordSeminarRequest(
        string SeminarTitle,
        string SeminarCategory,
        DateOnly? SeminarDate,
        decimal Hours,
        string? Venue,
        DateOnly? DateTo = null,
        string? Organizer = null,
        bool? CertificateIssued = null,
        string? CertificateRef = null,
        string? Remarks = null);
    public sealed record RecordActivityRequest(
        DateOnly? ActivityDate,
        string ActivityType,
        string Description,
        string? RoleParticipation = null,
        decimal? HoursQuantity = null,
        string? OrganizerUnit = null,
        string? EvidenceRef = null,
        string? Remarks = null);
}
