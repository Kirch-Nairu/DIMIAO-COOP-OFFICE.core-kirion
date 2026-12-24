using System.Text.Json;
using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AuditPrivacy.Contracts;
using DiCoPro.Modules.PlatformTenancy.Contracts;
using DiCoPro.Modules.PlatformTenancy.Domain;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;

namespace DiCoPro.Modules.PlatformTenancy.Infrastructure;

public sealed record LoginResult(AuthenticatedActor Actor, string RawSessionToken, bool MustChangePassword);

public sealed class PlatformTenancyService(
    IUnitOfWork unitOfWork,
    IBusinessClock clock,
    IActorContext actorContext,
    IAuditPrivacyService auditService,
    IConfiguration configuration) : IPlatformTenancyService
{
    private const int MaxFailedAttempts = 5;
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private TimeSpan SessionIdleTimeout =>
        TimeSpan.FromMinutes(Math.Max(1, configuration.GetValue<int?>("DICOPRO_SESSION_IDLE_MINUTES") ?? 15));

    public async Task<bool> HasAnyStaffUsersAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = "SELECT EXISTS (SELECT 1 FROM platform.staff_users);";
        return (bool)(await cmd.ExecuteScalarAsync(cancellationToken) ?? false);
    }

    public async Task<StaffUserDto> BootstrapInitialAdminAsync(
        string username,
        string fullName,
        string password,
        string role,
        CancellationToken cancellationToken)
    {
        if (role != CooperativeRoles.SystemAdmin && role != CooperativeRoles.BranchHead)
        {
            throw new DomainRuleException("INVALID_BOOTSTRAP_ROLE", "Initial admin must have role SystemAdmin or BranchHead.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await using var lockCmd = unitOfWork.Connection.CreateCommand();
            lockCmd.Transaction = unitOfWork.CurrentTransaction;
            lockCmd.CommandText = "SELECT COUNT(*) FROM platform.staff_users;";
            var existingCount = (long)(await lockCmd.ExecuteScalarAsync(cancellationToken) ?? 0L);
            if (existingCount > 0)
            {
                throw new ConflictOperationException("ALREADY_BOOTSTRAPPED", "Initial administrator account already exists.");
            }

            var user = await InsertStaffUserInternalAsync(username, fullName, password, role, mustChangePassword: false, cancellationToken);
            await EnsureDefaultOfficeProfileAsync(cancellationToken);

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "PlatformTenancy",
                "BootstrapInitialAdmin",
                "StaffUser",
                user.Id.ToString(),
                $"Bootstrapped initial administrator '{user.Username}' ({user.Role}).",
                AfterState: new { user.Username, user.Role }), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return user;
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<LoginResult> LoginAsync(string username, string password, string? clientIp, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await using var selectCmd = unitOfWork.Connection.CreateCommand();
            selectCmd.Transaction = unitOfWork.CurrentTransaction;
            selectCmd.CommandText = """
                SELECT id, username, full_name, role, password_hash, is_active, must_change_password, failed_login_count, locked_until_utc
                FROM platform.staff_users
                WHERE LOWER(username) = LOWER(@u)
                FOR UPDATE;
                """;
            selectCmd.Parameters.AddWithValue("u", username.Trim());

            Guid userId;
            string dbUsername, fullName, role, passwordHash;
            bool isActive, mustChangePassword;
            int failedCount;
            DateTimeOffset? lockedUntil;

            await using (var reader = await selectCmd.ExecuteReaderAsync(cancellationToken))
            {
                if (!await reader.ReadAsync(cancellationToken))
                {
                    throw new UnauthorizedAccessException("Invalid username or password.");
                }

                userId = reader.GetGuid(0);
                dbUsername = reader.GetString(1);
                fullName = reader.GetString(2);
                role = reader.GetString(3);
                passwordHash = reader.GetString(4);
                isActive = reader.GetBoolean(5);
                mustChangePassword = reader.GetBoolean(6);
                failedCount = reader.GetInt32(7);
                lockedUntil = reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8);
            }

            if (!isActive)
            {
                throw new UnauthorizedAccessException("Account is deactivated.");
            }

            var now = clock.UtcNow;
            if (lockedUntil.HasValue && lockedUntil.Value > now)
            {
                throw new UnauthorizedAccessException("Account is temporarily locked due to repeated failed login attempts.");
            }

            if (!PasswordHasher.VerifyPassword(password, passwordHash))
            {
                var nextFailed = failedCount + 1;
                DateTimeOffset? nextLock = nextFailed >= MaxFailedAttempts ? now.Add(LockoutDuration) : null;
                await using var failCmd = unitOfWork.Connection.CreateCommand();
                failCmd.Transaction = unitOfWork.CurrentTransaction;
                failCmd.CommandText = """
                    UPDATE platform.staff_users
                    SET failed_login_count = @fc, locked_until_utc = @lu
                    WHERE id = @id;
                    """;
                failCmd.Parameters.AddWithValue("fc", nextFailed);
                failCmd.Parameters.AddWithValue("lu", (object?)nextLock ?? DBNull.Value);
                failCmd.Parameters.AddWithValue("id", userId);
                await failCmd.ExecuteNonQueryAsync(cancellationToken);

                await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                    "PlatformTenancy",
                    "LoginFailed",
                    "StaffUser",
                    userId.ToString(),
                    $"Failed login attempt #{nextFailed} for '{dbUsername}'." + (nextLock.HasValue ? " Account locked." : string.Empty)), cancellationToken);

                await unitOfWork.CommitAsync(cancellationToken);
                throw new UnauthorizedAccessException(nextLock.HasValue
                    ? "Account locked after 5 failed login attempts."
                    : "Invalid username or password.");
            }

            await using (var resetCmd = unitOfWork.Connection.CreateCommand())
            {
                resetCmd.Transaction = unitOfWork.CurrentTransaction;
                resetCmd.CommandText = "UPDATE platform.staff_users SET failed_login_count = 0, locked_until_utc = NULL WHERE id = @id;";
                resetCmd.Parameters.AddWithValue("id", userId);
                await resetCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            var sessionId = Guid.NewGuid();
            var rawToken = PasswordHasher.GenerateSecureToken();
            var tokenHash = PasswordHasher.ComputeSha256Hex(rawToken);
            var expiresAt = now.Add(SessionIdleTimeout);

            await using (var sessCmd = unitOfWork.Connection.CreateCommand())
            {
                sessCmd.Transaction = unitOfWork.CurrentTransaction;
                sessCmd.CommandText = """
                    INSERT INTO platform.sessions (id, token_hash, user_id, created_at_utc, last_seen_at_utc, expires_at_utc, client_ip)
                    VALUES (@id, @th, @uid, @now, @now, @exp, @ip);
                    """;
                sessCmd.Parameters.AddWithValue("id", sessionId);
                sessCmd.Parameters.AddWithValue("th", tokenHash);
                sessCmd.Parameters.AddWithValue("uid", userId);
                sessCmd.Parameters.AddWithValue("now", now);
                sessCmd.Parameters.AddWithValue("exp", expiresAt);
                sessCmd.Parameters.AddWithValue("ip", (object?)clientIp ?? DBNull.Value);
                await sessCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            var actor = new AuthenticatedActor(userId, dbUsername, fullName, role, sessionId);
            actorContext.SetActor(actor);

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "PlatformTenancy",
                "LoginSucceeded",
                "Session",
                sessionId.ToString(),
                $"Staff user '{dbUsername}' ({role}) signed in."), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return new LoginResult(actor, rawToken, mustChangePassword);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task LogoutAsync(CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireAuthenticated();
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await using var cmd = unitOfWork.Connection.CreateCommand();
            cmd.Transaction = unitOfWork.CurrentTransaction;
            cmd.CommandText = "UPDATE platform.sessions SET revoked_at_utc = @now WHERE id = @sid;";
            cmd.Parameters.AddWithValue("now", clock.UtcNow);
            cmd.Parameters.AddWithValue("sid", actor.SessionId);
            await cmd.ExecuteNonQueryAsync(cancellationToken);

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "PlatformTenancy",
                "Logout",
                "Session",
                actor.SessionId.ToString(),
                $"Staff user '{actor.Username}' signed out."), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<AuthenticatedActor?> ValidateSessionTokenAsync(string rawSessionToken, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(rawSessionToken))
        {
            return null;
        }

        await unitOfWork.OpenAsync(cancellationToken);
        var tokenHash = PasswordHasher.ComputeSha256Hex(rawSessionToken);
        var now = clock.UtcNow;

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT s.id, u.id, u.username, u.full_name, u.role, s.expires_at_utc, s.revoked_at_utc, u.is_active
            FROM platform.sessions s
            INNER JOIN platform.staff_users u ON u.id = s.user_id
            WHERE s.token_hash = @th;
            """;
        cmd.Parameters.AddWithValue("th", tokenHash);

        Guid sessionId, userId;
        string username, fullName, role;
        DateTimeOffset expiresAt;
        DateTimeOffset? revokedAt;
        bool isActive;

        await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
            {
                return null;
            }

            sessionId = reader.GetGuid(0);
            userId = reader.GetGuid(1);
            username = reader.GetString(2);
            fullName = reader.GetString(3);
            role = reader.GetString(4);
            expiresAt = reader.GetFieldValue<DateTimeOffset>(5);
            revokedAt = reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6);
            isActive = reader.GetBoolean(7);
        }

        if (!isActive || revokedAt.HasValue || expiresAt <= now)
        {
            return null;
        }

        await using var touchCmd = unitOfWork.Connection.CreateCommand();
        touchCmd.Transaction = unitOfWork.CurrentTransaction;
        touchCmd.CommandText = "UPDATE platform.sessions SET last_seen_at_utc = @now, expires_at_utc = @exp WHERE id = @sid;";
        touchCmd.Parameters.AddWithValue("now", now);
        touchCmd.Parameters.AddWithValue("exp", now.Add(SessionIdleTimeout));
        touchCmd.Parameters.AddWithValue("sid", sessionId);
        await touchCmd.ExecuteNonQueryAsync(cancellationToken);

        return new AuthenticatedActor(userId, username, fullName, role, sessionId);
    }

    public async Task<StaffUserDto> CreateStaffUserAsync(
        string username,
        string fullName,
        string password,
        string role,
        CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.SystemAdmin, CooperativeRoles.BranchHead);
        if (!CooperativeRoles.All.Contains(role, StringComparer.Ordinal))
        {
            throw new DomainRuleException("INVALID_ROLE", $"Unsupported role '{role}'.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var user = await InsertStaffUserInternalAsync(username, fullName, password, role, mustChangePassword: true, cancellationToken);
            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "PlatformTenancy",
                "CreateStaffUser",
                "StaffUser",
                user.Id.ToString(),
                $"Created staff account '{user.Username}' with role '{user.Role}'.",
                AfterState: new { user.Username, user.FullName, user.Role }), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return user;
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<IReadOnlyList<StaffUserDto>> ListStaffUsersAsync(CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.SystemAdmin, CooperativeRoles.BranchHead, CooperativeRoles.AuditOversight);
        await unitOfWork.OpenAsync(cancellationToken);

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, username, full_name, role, is_active, must_change_password, failed_login_count, locked_until_utc, created_at_utc
            FROM platform.staff_users
            ORDER BY created_at_utc ASC;
            """;

        var list = new List<StaffUserDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new StaffUserDto(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetBoolean(4),
                reader.GetBoolean(5),
                reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7),
                reader.GetFieldValue<DateTimeOffset>(8)));
        }

        return list;
    }

    public async Task<OfficeProfileDto> GetOfficeProfileAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await EnsureDefaultOfficeProfileAsync(cancellationToken);

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, cooperative_name, branch_name, cda_registration_no, municipality, province,
                   fiscal_year_start_month, member_id_prefix, member_id_pad_length, member_capacity,
                   onboarding_state, small_branch_override_enabled, cut_off_date, enabled_modules_jsonb::text
            FROM platform.office_profiles
            LIMIT 1;
            """;

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new NotFoundDomainException("Office profile is not initialized.");
        }

        var enabledModules = JsonSerializer.Deserialize<List<string>>(reader.GetString(13), JsonOptions) ?? [];
        return new OfficeProfileDto(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetInt32(6),
            reader.GetString(7),
            reader.GetInt32(8),
            reader.GetInt32(9),
            reader.GetString(10),
            reader.GetBoolean(11),
            reader.IsDBNull(12) ? null : reader.GetFieldValue<DateOnly>(12),
            enabledModules);
    }

    public async Task<OfficeProfileDto> SaveOfficeProfileStepAsync(
        string cooperativeName,
        string branchName,
        string cdaRegistrationNo,
        string municipality,
        string province,
        int fiscalYearStartMonth,
        string memberIdPrefix,
        int memberIdPadLength,
        int memberCapacity,
        bool? smallBranchOverrideEnabled,
        CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.SystemAdmin, CooperativeRoles.BranchHead);
        if (string.IsNullOrWhiteSpace(cooperativeName))
        {
            throw new DomainRuleException("COOP_NAME_REQUIRED", "Cooperative name is required.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var current = await GetOfficeProfileAsync(cancellationToken);

            // Small-branch override may ONLY be modified during initial onboarding (never silently flipped after LIVE_OPERATIONS).
            var nextOverride = current.SmallBranchOverrideEnabled;
            if (smallBranchOverrideEnabled.HasValue)
            {
                if (current.OnboardingState == OnboardingStates.LiveOperations && smallBranchOverrideEnabled.Value != current.SmallBranchOverrideEnabled)
                {
                    throw new DomainRuleException(
                        "SMALL_BRANCH_OVERRIDE_LOCKED",
                        "Small-branch single-approver override can only be configured during initial onboarding.");
                }

                nextOverride = smallBranchOverrideEnabled.Value;
            }

            var nextState = current.OnboardingState == OnboardingStates.Step1OfficeProfile
                ? OnboardingStates.Step2Modules
                : current.OnboardingState;

            await using var cmd = unitOfWork.Connection.CreateCommand();
            cmd.Transaction = unitOfWork.CurrentTransaction;
            cmd.CommandText = """
                UPDATE platform.office_profiles
                SET cooperative_name = @cname,
                    branch_name = @bname,
                    cda_registration_no = @cda,
                    municipality = @mun,
                    province = @prov,
                    fiscal_year_start_month = @fym,
                    member_id_prefix = @prefix,
                    member_id_pad_length = @pad,
                    member_capacity = @cap,
                    small_branch_override_enabled = @sbo,
                    onboarding_state = @state,
                    updated_at_utc = @now
                WHERE id = @id;
                """;
            cmd.Parameters.AddWithValue("cname", cooperativeName.Trim());
            cmd.Parameters.AddWithValue("bname", branchName.Trim());
            cmd.Parameters.AddWithValue("cda", cdaRegistrationNo.Trim());
            cmd.Parameters.AddWithValue("mun", municipality.Trim());
            cmd.Parameters.AddWithValue("prov", province.Trim());
            cmd.Parameters.AddWithValue("fym", Math.Clamp(fiscalYearStartMonth, 1, 12));
            cmd.Parameters.AddWithValue("prefix", string.IsNullOrWhiteSpace(memberIdPrefix) ? "DCP-" : memberIdPrefix.Trim());
            cmd.Parameters.AddWithValue("pad", Math.Clamp(memberIdPadLength, 3, 8));
            cmd.Parameters.AddWithValue("cap", Math.Max(100, memberCapacity));
            cmd.Parameters.AddWithValue("sbo", nextOverride);
            cmd.Parameters.AddWithValue("state", nextState);
            cmd.Parameters.AddWithValue("now", clock.UtcNow);
            cmd.Parameters.AddWithValue("id", current.Id);
            await cmd.ExecuteNonQueryAsync(cancellationToken);

            var updated = await GetOfficeProfileAsync(cancellationToken);
            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "PlatformTenancy",
                "UpdateOfficeProfile",
                "OfficeProfile",
                current.Id.ToString(),
                $"Updated office profile '{updated.CooperativeName}' ({updated.BranchName}). Onboarding state: {updated.OnboardingState}.",
                OverrideUsed: updated.SmallBranchOverrideEnabled,
                BeforeState: current,
                AfterState: updated), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return updated;
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<OfficeProfileDto> SaveEnabledModulesStepAsync(
        IReadOnlyList<string> enabledModules,
        CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.SystemAdmin, CooperativeRoles.BranchHead);
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var current = await GetOfficeProfileAsync(cancellationToken);
            var normalized = enabledModules.Where(m => !string.IsNullOrWhiteSpace(m)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var nextState = current.OnboardingState == OnboardingStates.Step2Modules
                ? OnboardingStates.Step3PolicySeed
                : current.OnboardingState;

            await using var cmd = unitOfWork.Connection.CreateCommand();
            cmd.Transaction = unitOfWork.CurrentTransaction;
            cmd.CommandText = """
                UPDATE platform.office_profiles
                SET enabled_modules_jsonb = @mods,
                    onboarding_state = @state,
                    updated_at_utc = @now
                WHERE id = @id;
                """;
            cmd.Parameters.Add(new NpgsqlParameter("mods", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(normalized, JsonOptions) });
            cmd.Parameters.AddWithValue("state", nextState);
            cmd.Parameters.AddWithValue("now", clock.UtcNow);
            cmd.Parameters.AddWithValue("id", current.Id);
            await cmd.ExecuteNonQueryAsync(cancellationToken);

            var updated = await GetOfficeProfileAsync(cancellationToken);
            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "PlatformTenancy",
                "UpdateEnabledModules",
                "OfficeProfile",
                current.Id.ToString(),
                $"Configured {normalized.Count} enabled cooperative modules. Onboarding state: {updated.OnboardingState}.",
                AfterState: new { enabledModules = normalized, updated.OnboardingState }), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return updated;
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task RequireLiveOrPilotAllowedAsync(bool allowPilot, CancellationToken cancellationToken)
    {
        var office = await GetOfficeProfileAsync(cancellationToken);
        if (office.OnboardingState == OnboardingStates.LiveOperations)
        {
            return;
        }

        if (allowPilot && (office.OnboardingState == OnboardingStates.Step6aPilotImport || office.OnboardingState == OnboardingStates.Step6bCutoffImport))
        {
            return;
        }

        throw new DomainRuleException(
            "ONBOARDING_NOT_LIVE",
            $"Operational posting is locked while onboarding is in state '{office.OnboardingState}'. Complete Opening Balance Lock first.");
    }

    public async Task<bool> IsSmallBranchOverrideEnabledAsync(CancellationToken cancellationToken)
    {
        var office = await GetOfficeProfileAsync(cancellationToken);
        return office.SmallBranchOverrideEnabled;
    }

    public async Task AdvanceOnboardingStateAsync(string targetState, DateOnly? cutOffDate, CancellationToken cancellationToken)
    {
        var office = await GetOfficeProfileAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            UPDATE platform.office_profiles
            SET onboarding_state = @state,
                cut_off_date = COALESCE(@cutoff, cut_off_date),
                updated_at_utc = @now
            WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("state", targetState);
        cmd.Parameters.AddWithValue("cutoff", (object?)cutOffDate ?? DBNull.Value);
        cmd.Parameters.AddWithValue("now", clock.UtcNow);
        cmd.Parameters.AddWithValue("id", office.Id);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IdempotencyReplayResult> CheckIdempotencyAsync(
        string idempotencyKey,
        Guid actorUserId,
        string endpoint,
        string requestHash,
        CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT request_hash, response_status, response_body_jsonb::text
            FROM platform.idempotency_keys
            WHERE idempotency_key = @key AND actor_user_id = @uid AND endpoint = @ep;
            """;
        cmd.Parameters.AddWithValue("key", idempotencyKey);
        cmd.Parameters.AddWithValue("uid", actorUserId);
        cmd.Parameters.AddWithValue("ep", endpoint);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return new IdempotencyReplayResult(false, null, null);
        }

        var existingHash = reader.GetString(0);
        if (!string.Equals(existingHash, requestHash, StringComparison.Ordinal))
        {
            throw new ConflictOperationException(
                "IDEMPOTENCY_KEY_REUSED_WITH_DIFFERENT_PAYLOAD",
                "Idempotency-Key was already used with a different request payload.");
        }

        return new IdempotencyReplayResult(true, reader.GetInt32(1), reader.GetString(2));
    }

    public async Task SaveIdempotencyResponseAsync(
        string idempotencyKey,
        Guid actorUserId,
        string endpoint,
        string requestHash,
        int statusCode,
        string responseBodyJson,
        CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            INSERT INTO platform.idempotency_keys
                (idempotency_key, actor_user_id, endpoint, request_hash, response_status, response_body_jsonb, created_at_utc)
            VALUES
                (@key, @uid, @ep, @rhash, @status, @body, @now)
            ON CONFLICT (idempotency_key, actor_user_id, endpoint) DO NOTHING;
            """;
        cmd.Parameters.AddWithValue("key", idempotencyKey);
        cmd.Parameters.AddWithValue("uid", actorUserId);
        cmd.Parameters.AddWithValue("ep", endpoint);
        cmd.Parameters.AddWithValue("rhash", requestHash);
        cmd.Parameters.AddWithValue("status", statusCode);
        cmd.Parameters.Add(new NpgsqlParameter("body", NpgsqlDbType.Jsonb) { Value = responseBodyJson });
        cmd.Parameters.AddWithValue("now", clock.UtcNow);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<StaffUserDto> InsertStaffUserInternalAsync(
        string username,
        string fullName,
        string password,
        string role,
        bool mustChangePassword,
        CancellationToken cancellationToken)
    {
        var cleanUser = username.Trim();
        if (string.IsNullOrWhiteSpace(cleanUser) || string.IsNullOrWhiteSpace(fullName))
        {
            throw new DomainRuleException("INVALID_STAFF_USER", "Username and full name are required.");
        }

        var id = Guid.NewGuid();
        var now = clock.UtcNow;
        var hash = PasswordHasher.HashPassword(password);

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            INSERT INTO platform.staff_users
                (id, username, full_name, role, password_hash, is_active, must_change_password, failed_login_count, created_at_utc)
            VALUES
                (@id, @u, @fn, @role, @ph, TRUE, @mcp, 0, @now);
            """;
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("u", cleanUser);
        cmd.Parameters.AddWithValue("fn", fullName.Trim());
        cmd.Parameters.AddWithValue("role", role);
        cmd.Parameters.AddWithValue("ph", hash);
        cmd.Parameters.AddWithValue("mcp", mustChangePassword);
        cmd.Parameters.AddWithValue("now", now);

        try
        {
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (PostgresException pgEx) when (pgEx.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new ConflictOperationException("DUPLICATE_USERNAME", $"Username '{cleanUser}' already exists.");
        }

        return new StaffUserDto(id, cleanUser, fullName.Trim(), role, true, mustChangePassword, 0, null, now);
    }

    private async Task EnsureDefaultOfficeProfileAsync(CancellationToken cancellationToken)
    {
        await using var checkCmd = unitOfWork.Connection.CreateCommand();
        checkCmd.Transaction = unitOfWork.CurrentTransaction;
        checkCmd.CommandText = "SELECT COUNT(*) FROM platform.office_profiles;";
        var count = (long)(await checkCmd.ExecuteScalarAsync(cancellationToken) ?? 0L);
        if (count > 0) return;

        var defaultModules = JsonSerializer.Serialize(
            new[] { "Membership", "AgriNcfrs", "CbuShareCapital", "Savings", "Lending", "CommercialPatronage", "Treasury", "AccountingGl", "Documents" },
            JsonOptions);

        await using var insertCmd = unitOfWork.Connection.CreateCommand();
        insertCmd.Transaction = unitOfWork.CurrentTransaction;
        insertCmd.CommandText = """
            INSERT INTO platform.office_profiles
                (id, cooperative_name, branch_name, cda_registration_no, municipality, province,
                 fiscal_year_start_month, member_id_prefix, member_id_pad_length, member_capacity,
                 onboarding_state, small_branch_override_enabled, enabled_modules_jsonb, updated_at_utc)
            VALUES
                (@id, 'DiCoPro MPC', 'Main Office', 'PENDING-CDA-REG', 'Dimiao', 'Bohol',
                 1, 'DCP-', 4, 1200, @state, FALSE, @mods, @now);
            """;
        insertCmd.Parameters.AddWithValue("id", Guid.NewGuid());
        insertCmd.Parameters.AddWithValue("state", OnboardingStates.Step1OfficeProfile);
        insertCmd.Parameters.Add(new NpgsqlParameter("mods", NpgsqlDbType.Jsonb) { Value = defaultModules });
        insertCmd.Parameters.AddWithValue("now", clock.UtcNow);
        await insertCmd.ExecuteNonQueryAsync(cancellationToken);
    }
}
