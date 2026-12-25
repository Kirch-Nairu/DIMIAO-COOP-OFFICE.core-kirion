using System.Text.Json;
using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AuditPrivacy.Contracts;
using DiCoPro.Modules.PlatformTenancy.Contracts;
using DiCoPro.Modules.PlatformTenancy.Domain;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;

namespace DiCoPro.Modules.PlatformTenancy.Infrastructure;

public sealed record LoginResult(AuthenticatedActor Actor, string RawSessionToken, bool MustChangePassword, bool MfaEnabled);
public sealed record MfaSetupResult(string SecretBase32, string OtpAuthUri, IReadOnlyList<string> RecoveryCodes);

public sealed class PlatformTenancyService(
    IUnitOfWork unitOfWork,
    NpgsqlDataSource dataSource,
    IBusinessClock clock,
    IActorContext actorContext,
    IAuditPrivacyService auditService,
    IConfiguration configuration) : IPlatformTenancyService
{
    private const int MaxFailedAttempts = 5;
    private const long BootstrapAdvisoryLockKey = 728_190_441L;
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan AbsoluteMaxSessionLifetime = TimeSpan.FromHours(12);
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
            // Serialize concurrent first-time bootstrap requests across LAN workstations
            await using (var advLock = unitOfWork.Connection.CreateCommand())
            {
                advLock.Transaction = unitOfWork.CurrentTransaction;
                advLock.CommandText = "SELECT pg_advisory_xact_lock(@lockKey);";
                advLock.Parameters.AddWithValue("lockKey", BootstrapAdvisoryLockKey);
                await advLock.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var lockCmd = unitOfWork.Connection.CreateCommand())
            {
                lockCmd.Transaction = unitOfWork.CurrentTransaction;
                lockCmd.CommandText = "SELECT COUNT(*) FROM platform.staff_users;";
                var existingCount = (long)(await lockCmd.ExecuteScalarAsync(cancellationToken) ?? 0L);
                if (existingCount > 0)
                {
                    throw new ConflictOperationException("ALREADY_BOOTSTRAPPED", "Initial administrator account already exists.");
                }
            }

            var user = await InsertStaffUserInternalAsync(username, fullName, password, role, mustChangePassword: false, cancellationToken);
            await EnsureDefaultOfficeProfileInActiveTxAsync(cancellationToken);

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

    public async Task<LoginResult> LoginAsync(
        string username,
        string password,
        string? clientIp,
        CancellationToken cancellationToken,
        string? totpCode = null,
        string? recoveryCode = null)
    {
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await using var selectCmd = unitOfWork.Connection.CreateCommand();
            selectCmd.Transaction = unitOfWork.CurrentTransaction;
            selectCmd.CommandText = """
                SELECT id, username, full_name, role, password_hash, is_active, must_change_password,
                       failed_login_count, locked_until_utc, totp_enabled, totp_secret_base32,
                       totp_last_used_step, totp_recovery_hashes_jsonb::text
                FROM platform.staff_users
                WHERE LOWER(username) = LOWER(@u)
                FOR UPDATE;
                """;
            selectCmd.Parameters.AddWithValue("u", (username ?? string.Empty).Trim());

            Guid userId;
            string dbUsername, fullName, role, passwordHash;
            bool isActive, mustChangePassword, totpEnabled;
            int failedCount;
            DateTimeOffset? lockedUntil;
            string? totpSecret, recoveryHashesJson;
            long? totpLastUsedStep;

            await using (var reader = await selectCmd.ExecuteReaderAsync(cancellationToken))
            {
                if (!await reader.ReadAsync(cancellationToken))
                {
                    // Constant-time dummy PBKDF2 verification prevents username timing enumeration
                    PasswordHasher.RunConstantTimeDummyVerify(password);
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
                totpEnabled = reader.GetBoolean(9);
                totpSecret = reader.IsDBNull(10) ? null : reader.GetString(10);
                totpLastUsedStep = reader.IsDBNull(11) ? null : reader.GetInt64(11);
                recoveryHashesJson = reader.IsDBNull(12) ? null : reader.GetString(12);
            }

            var now = clock.UtcNow;
            if (!isActive)
            {
                PasswordHasher.RunConstantTimeDummyVerify(password);
                throw new UnauthorizedAccessException("Invalid username or password.");
            }

            if (lockedUntil.HasValue && lockedUntil.Value > now)
            {
                PasswordHasher.RunConstantTimeDummyVerify(password);
                throw new UnauthorizedAccessException("Invalid username or password.");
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
                throw new UnauthorizedAccessException("Invalid username or password.");
            }

            long? updatedTotpStep = totpLastUsedStep;
            string? updatedRecoveryJson = recoveryHashesJson;

            if (totpEnabled)
            {
                if (string.IsNullOrWhiteSpace(totpCode) && string.IsNullOrWhiteSpace(recoveryCode))
                {
                    throw new MfaChallengeRequiredException("Google Authenticator 6-digit TOTP code (or recovery code) is required.");
                }

                var mfaOk = false;
                if (!string.IsNullOrWhiteSpace(totpCode) && !string.IsNullOrWhiteSpace(totpSecret))
                {
                    if (TotpAuthenticator.TryVerifyCode(totpSecret, totpCode, now, totpLastUsedStep, out var matchedStep))
                    {
                        mfaOk = true;
                        updatedTotpStep = matchedStep;
                    }
                }
                else if (!string.IsNullOrWhiteSpace(recoveryCode) && !string.IsNullOrWhiteSpace(recoveryHashesJson))
                {
                    var hashes = JsonSerializer.Deserialize<List<string>>(recoveryHashesJson, JsonOptions) ?? [];
                    var candidateHash = PasswordHasher.ComputeSha256Hex(recoveryCode.Trim().ToUpperInvariant());
                    if (hashes.Remove(candidateHash))
                    {
                        mfaOk = true;
                        updatedRecoveryJson = JsonSerializer.Serialize(hashes, JsonOptions);
                    }
                }

                if (!mfaOk)
                {
                    var nextFailed = failedCount + 1;
                    DateTimeOffset? nextLock = nextFailed >= MaxFailedAttempts ? now.Add(LockoutDuration) : null;
                    await using (var failCmd = unitOfWork.Connection.CreateCommand())
                    {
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
                    }

                    await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                        "PlatformTenancy",
                        "MfaVerificationFailed",
                        "StaffUser",
                        userId.ToString(),
                        $"Invalid or replayed TOTP/recovery code attempt #{nextFailed} for '{dbUsername}'." + (nextLock.HasValue ? " Account locked." : string.Empty)), cancellationToken);
                    await unitOfWork.CommitAsync(cancellationToken);
                    throw new UnauthorizedAccessException("Invalid or expired authenticator code.");
                }
            }

            await using (var resetCmd = unitOfWork.Connection.CreateCommand())
            {
                resetCmd.Transaction = unitOfWork.CurrentTransaction;
                resetCmd.CommandText = """
                    UPDATE platform.staff_users
                    SET failed_login_count = 0,
                        locked_until_utc = NULL,
                        totp_last_used_step = @step,
                        totp_recovery_hashes_jsonb = @rec
                    WHERE id = @id;
                    """;
                resetCmd.Parameters.AddWithValue("step", (object?)updatedTotpStep ?? DBNull.Value);
                resetCmd.Parameters.Add(new NpgsqlParameter("rec", NpgsqlDbType.Jsonb) { Value = (object?)updatedRecoveryJson ?? DBNull.Value });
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

            var actor = new AuthenticatedActor(userId, dbUsername, fullName, role, sessionId, mustChangePassword, totpEnabled);
            actorContext.SetActor(actor);

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "PlatformTenancy",
                "LoginSucceeded",
                "Session",
                sessionId.ToString(),
                $"Staff user '{dbUsername}' ({role}) signed in" + (totpEnabled ? " with TOTP MFA." : ".")), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return new LoginResult(actor, rawToken, mustChangePassword, totpEnabled);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<MfaSetupResult> BeginTotpEnrollmentAsync(string currentPassword, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireAuthenticated();
        if (string.IsNullOrWhiteSpace(currentPassword))
        {
            throw new UnauthorizedAccessException("Current password is required to configure TOTP MFA.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            string passwordHash;
            bool alreadyEnabled;
            await using (var selCmd = unitOfWork.Connection.CreateCommand())
            {
                selCmd.Transaction = unitOfWork.CurrentTransaction;
                selCmd.CommandText = "SELECT password_hash, totp_enabled FROM platform.staff_users WHERE id = @id FOR UPDATE;";
                selCmd.Parameters.AddWithValue("id", actor.UserId);
                await using var r = await selCmd.ExecuteReaderAsync(cancellationToken);
                if (!await r.ReadAsync(cancellationToken))
                {
                    throw new NotFoundDomainException("Staff user not found.");
                }

                passwordHash = r.GetString(0);
                alreadyEnabled = r.GetBoolean(1);
            }

            if (!PasswordHasher.VerifyPassword(currentPassword, passwordHash))
            {
                throw new UnauthorizedAccessException("Current password is incorrect.");
            }

            if (alreadyEnabled)
            {
                throw new ConflictOperationException(
                    "MFA_ALREADY_ENABLED",
                    "TOTP MFA is already enabled on this account. Disable MFA before re-enrolling.");
            }

            var office = await GetOfficeProfileAsync(cancellationToken);
            var secret = TotpAuthenticator.GenerateBase32Secret();
            var recoveryCodes = TotpAuthenticator.GenerateRecoveryCodes(8);
            var recoveryHashes = recoveryCodes.Select(c => PasswordHasher.ComputeSha256Hex(c.ToUpperInvariant())).ToList();

            await using (var updCmd = unitOfWork.Connection.CreateCommand())
            {
                updCmd.Transaction = unitOfWork.CurrentTransaction;
                updCmd.CommandText = """
                    UPDATE platform.staff_users
                    SET totp_secret_base32 = @sec,
                        totp_last_used_step = NULL,
                        totp_recovery_hashes_jsonb = @rec
                    WHERE id = @id;
                    """;
                updCmd.Parameters.AddWithValue("sec", secret);
                updCmd.Parameters.Add(new NpgsqlParameter("rec", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(recoveryHashes, JsonOptions) });
                updCmd.Parameters.AddWithValue("id", actor.UserId);
                await updCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "PlatformTenancy",
                "BeginTotpEnrollment",
                "StaffUser",
                actor.UserId.ToString(),
                $"Initiated offline Google Authenticator TOTP enrollment for '{actor.Username}'."), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            var uri = TotpAuthenticator.BuildOtpAuthUri(office.CooperativeName, actor.Username, secret);
            return new MfaSetupResult(secret, uri, recoveryCodes);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task ConfirmTotpEnrollmentAsync(string totpCode, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireAuthenticated();
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            string? secret;
            await using (var selCmd = unitOfWork.Connection.CreateCommand())
            {
                selCmd.Transaction = unitOfWork.CurrentTransaction;
                selCmd.CommandText = "SELECT totp_secret_base32 FROM platform.staff_users WHERE id = @id FOR UPDATE;";
                selCmd.Parameters.AddWithValue("id", actor.UserId);
                var scalar = await selCmd.ExecuteScalarAsync(cancellationToken);
                secret = scalar is null || scalar is DBNull ? null : (string)scalar;
            }

            if (string.IsNullOrWhiteSpace(secret))
            {
                throw new DomainRuleException("MFA_NOT_INITIATED", "Run POST /api/v1/auth/mfa/setup before verifying a TOTP code.");
            }

            if (!TotpAuthenticator.TryVerifyCode(secret, totpCode, clock.UtcNow, null, out var matchedStep))
            {
                throw new DomainRuleException("INVALID_TOTP_CODE", "Invalid 6-digit Google Authenticator TOTP code.");
            }

            await using (var updCmd = unitOfWork.Connection.CreateCommand())
            {
                updCmd.Transaction = unitOfWork.CurrentTransaction;
                updCmd.CommandText = "UPDATE platform.staff_users SET totp_enabled = TRUE, totp_last_used_step = @step WHERE id = @id;";
                updCmd.Parameters.AddWithValue("step", matchedStep);
                updCmd.Parameters.AddWithValue("id", actor.UserId);
                await updCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "PlatformTenancy",
                "EnableTotpMfa",
                "StaffUser",
                actor.UserId.ToString(),
                $"Enabled offline Google Authenticator TOTP MFA for '{actor.Username}'."), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task DisableTotpMfaAsync(string currentPassword, string? totpCode, string? recoveryCode, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireAuthenticated();
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            string hash;
            string? secret;
            bool enabled;
            long? lastStep;
            string? recoveryHashesJson;
            await using (var selCmd = unitOfWork.Connection.CreateCommand())
            {
                selCmd.Transaction = unitOfWork.CurrentTransaction;
                selCmd.CommandText = "SELECT password_hash, totp_secret_base32, totp_enabled, totp_last_used_step, totp_recovery_hashes_jsonb::text FROM platform.staff_users WHERE id = @id FOR UPDATE;";
                selCmd.Parameters.AddWithValue("id", actor.UserId);
                await using var r = await selCmd.ExecuteReaderAsync(cancellationToken);
                if (!await r.ReadAsync(cancellationToken))
                    throw new NotFoundDomainException("Staff user not found.");
                hash = r.GetString(0);
                secret = r.IsDBNull(1) ? null : r.GetString(1);
                enabled = r.GetBoolean(2);
                lastStep = r.IsDBNull(3) ? null : r.GetInt64(3);
                recoveryHashesJson = r.IsDBNull(4) ? null : r.GetString(4);
            }

            if (!PasswordHasher.VerifyPassword(currentPassword, hash))
            {
                throw new UnauthorizedAccessException("Current password is incorrect.");
            }

            if (enabled)
            {
                var verified = false;
                if (!string.IsNullOrWhiteSpace(totpCode) && !string.IsNullOrWhiteSpace(secret))
                {
                    verified = TotpAuthenticator.TryVerifyCode(secret, totpCode, clock.UtcNow, lastStep, out _);
                }

                if (!verified && !string.IsNullOrWhiteSpace(recoveryCode) && !string.IsNullOrWhiteSpace(recoveryHashesJson))
                {
                    var hashes = JsonSerializer.Deserialize<List<string>>(recoveryHashesJson, JsonOptions) ?? [];
                    var candidateHash = PasswordHasher.ComputeSha256Hex(recoveryCode.Trim().ToUpperInvariant());
                    if (hashes.Remove(candidateHash))
                    {
                        verified = true;
                    }
                }

                if (!verified)
                {
                    throw new DomainRuleException("INVALID_TOTP_CODE", "A valid 6-digit authenticator code or unused recovery code is required to disable MFA.");
                }
            }

            await using (var updCmd = unitOfWork.Connection.CreateCommand())
            {
                updCmd.Transaction = unitOfWork.CurrentTransaction;
                updCmd.CommandText = "UPDATE platform.staff_users SET totp_enabled = FALSE, totp_secret_base32 = NULL, totp_last_used_step = NULL, totp_recovery_hashes_jsonb = NULL WHERE id = @id;";
                updCmd.Parameters.AddWithValue("id", actor.UserId);
                await updCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "PlatformTenancy",
                "DisableTotpMfa",
                "StaffUser",
                actor.UserId.ToString(),
                $"Disabled TOTP MFA for '{actor.Username}'."), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            actorContext.SetActor(actor with { MfaEnabled = false });
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task ChangeOwnPasswordAsync(string currentPassword, string newPassword, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireAuthenticated();
        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 8)
        {
            throw new DomainRuleException("WEAK_PASSWORD", "New password must be at least 8 characters long.");
        }

        if (string.Equals(currentPassword, newPassword, StringComparison.Ordinal))
        {
            throw new DomainRuleException("PASSWORD_REUSE_BLOCKED", "New password must be different from your current password.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            string currentHash;
            await using (var selCmd = unitOfWork.Connection.CreateCommand())
            {
                selCmd.Transaction = unitOfWork.CurrentTransaction;
                selCmd.CommandText = "SELECT password_hash FROM platform.staff_users WHERE id = @id FOR UPDATE;";
                selCmd.Parameters.AddWithValue("id", actor.UserId);
                var scalar = await selCmd.ExecuteScalarAsync(cancellationToken);
                if (scalar is null || scalar is DBNull)
                {
                    throw new NotFoundDomainException("Staff account was not found.");
                }

                currentHash = (string)scalar;
            }

            if (!PasswordHasher.VerifyPassword(currentPassword, currentHash))
            {
                throw new UnauthorizedAccessException("Current password is incorrect.");
            }

            var newHash = PasswordHasher.HashPassword(newPassword);
            await using (var updCmd = unitOfWork.Connection.CreateCommand())
            {
                updCmd.Transaction = unitOfWork.CurrentTransaction;
                updCmd.CommandText = "UPDATE platform.staff_users SET password_hash = @ph, must_change_password = FALSE WHERE id = @id;";
                updCmd.Parameters.AddWithValue("ph", newHash);
                updCmd.Parameters.AddWithValue("id", actor.UserId);
                await updCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            // Revoke all other sessions for this user while preserving the active session
            await using (var revCmd = unitOfWork.Connection.CreateCommand())
            {
                revCmd.Transaction = unitOfWork.CurrentTransaction;
                revCmd.CommandText = "UPDATE platform.sessions SET revoked_at_utc = @now WHERE user_id = @uid AND id <> @sid AND revoked_at_utc IS NULL;";
                revCmd.Parameters.AddWithValue("now", clock.UtcNow);
                revCmd.Parameters.AddWithValue("uid", actor.UserId);
                revCmd.Parameters.AddWithValue("sid", actor.SessionId);
                await revCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "PlatformTenancy",
                "ChangePassword",
                "StaffUser",
                actor.UserId.ToString(),
                $"Staff user '{actor.Username}' changed password and cleared must_change_password flag."), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            actorContext.SetActor(actor with { MustChangePassword = false });
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task VerifyCurrentUserPasswordAsync(string currentPassword, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireAuthenticated();
        if (string.IsNullOrWhiteSpace(currentPassword))
        {
            throw new UnauthorizedAccessException("Your account password is required to uncover masked member details.");
        }

        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = "SELECT password_hash, is_active FROM platform.staff_users WHERE id = @id;";
        cmd.Parameters.AddWithValue("id", actor.UserId);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            PasswordHasher.RunConstantTimeDummyVerify(currentPassword);
            throw new UnauthorizedAccessException("Active staff account not found.");
        }

        var passwordHash = reader.GetString(0);
        var isActive = reader.GetBoolean(1);
        if (!isActive || !PasswordHasher.VerifyPassword(currentPassword, passwordHash))
        {
            throw new UnauthorizedAccessException("Incorrect password. Enter your current login password to reveal member details.");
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
            SELECT s.id, u.id, u.username, u.full_name, u.role, s.created_at_utc, s.expires_at_utc, s.revoked_at_utc, u.is_active, u.must_change_password, u.totp_enabled
            FROM platform.sessions s
            INNER JOIN platform.staff_users u ON u.id = s.user_id
            WHERE s.token_hash = @th;
            """;
        cmd.Parameters.AddWithValue("th", tokenHash);

        Guid sessionId, userId;
        string username, fullName, role;
        DateTimeOffset createdAt, expiresAt;
        DateTimeOffset? revokedAt;
        bool isActive, mustChangePassword, mfaEnabled;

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
            createdAt = reader.GetFieldValue<DateTimeOffset>(5);
            expiresAt = reader.GetFieldValue<DateTimeOffset>(6);
            revokedAt = reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7);
            isActive = reader.GetBoolean(8);
            mustChangePassword = reader.GetBoolean(9);
            mfaEnabled = reader.GetBoolean(10);
        }

        var absoluteLimit = createdAt.Add(AbsoluteMaxSessionLifetime);
        if (!isActive || revokedAt.HasValue || expiresAt <= now || now >= absoluteLimit)
        {
            return null;
        }

        var nextExpiry = now.Add(SessionIdleTimeout);
        if (nextExpiry > absoluteLimit)
        {
            nextExpiry = absoluteLimit;
        }

        await using var touchCmd = unitOfWork.Connection.CreateCommand();
        touchCmd.Transaction = unitOfWork.CurrentTransaction;
        touchCmd.CommandText = "UPDATE platform.sessions SET last_seen_at_utc = @now, expires_at_utc = @exp WHERE id = @sid;";
        touchCmd.Parameters.AddWithValue("now", now);
        touchCmd.Parameters.AddWithValue("exp", nextExpiry);
        touchCmd.Parameters.AddWithValue("sid", sessionId);
        await touchCmd.ExecuteNonQueryAsync(cancellationToken);

        return new AuthenticatedActor(userId, username, fullName, role, sessionId, mustChangePassword, mfaEnabled);
    }

    public async Task<StaffUserDto> CreateStaffUserAsync(
        string username,
        string fullName,
        string password,
        string role,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.SystemAdmin, CooperativeRoles.BranchHead);
        if (!CooperativeRoles.All.Contains(role, StringComparer.Ordinal))
        {
            throw new DomainRuleException("INVALID_ROLE", $"Unsupported role '{role}'.");
        }

        if (string.Equals(role, CooperativeRoles.SystemAdmin, StringComparison.Ordinal) &&
            !actor.IsInRole(CooperativeRoles.SystemAdmin))
        {
            throw new ForbiddenOperationException("Only an active System Admin can provision another System Admin account.");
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
                $"Created staff account '{user.Username}' with role '{user.Role}' (must change password on first login).",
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

    public async Task<StaffUserDto> UpdateStaffUserAsync(
        Guid userId,
        string fullName,
        string role,
        bool isActive,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.SystemAdmin, CooperativeRoles.BranchHead);
        if (string.IsNullOrWhiteSpace(fullName))
        {
            throw new DomainRuleException("INVALID_STAFF_USER", "Staff full name is required.");
        }

        if (!CooperativeRoles.All.Contains(role, StringComparer.Ordinal))
        {
            throw new DomainRuleException("INVALID_ROLE", $"Unsupported role '{role}'.");
        }

        if (userId == actor.UserId && !isActive)
        {
            throw new DomainRuleException("SELF_DEACTIVATION_BLOCKED", "You cannot deactivate your own active administrator account.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            // Lock active administrator rows in deterministic id order first to eliminate last-admin deactivation TOCTOU races
            var activeAdminIds = new List<Guid>();
            await using (var lockAdminsCmd = unitOfWork.Connection.CreateCommand())
            {
                lockAdminsCmd.Transaction = unitOfWork.CurrentTransaction;
                lockAdminsCmd.CommandText = """
                    SELECT id
                    FROM platform.staff_users
                    WHERE is_active = TRUE AND role IN ('BranchHead', 'SystemAdmin')
                    ORDER BY id ASC
                    FOR UPDATE;
                    """;
                await using var ar = await lockAdminsCmd.ExecuteReaderAsync(cancellationToken);
                while (await ar.ReadAsync(cancellationToken))
                {
                    activeAdminIds.Add(ar.GetGuid(0));
                }
            }

            var existing = await GetStaffUserForUpdateAsync(userId, cancellationToken);

            if (userId == actor.UserId && !string.Equals(existing.Role, role, StringComparison.Ordinal))
            {
                throw new ForbiddenOperationException("Self-role modification is prohibited. Another authorized administrator must update your role.");
            }

            if ((string.Equals(existing.Role, CooperativeRoles.SystemAdmin, StringComparison.Ordinal) ||
                 string.Equals(role, CooperativeRoles.SystemAdmin, StringComparison.Ordinal)) &&
                !actor.IsInRole(CooperativeRoles.SystemAdmin))
            {
                throw new ForbiddenOperationException("Only an active System Admin can assign or modify a System Admin account.");
            }

            var wasAdmin = existing.Role is CooperativeRoles.BranchHead or CooperativeRoles.SystemAdmin;
            var remainsActiveAdmin = isActive && role is CooperativeRoles.BranchHead or CooperativeRoles.SystemAdmin;
            if (wasAdmin && existing.IsActive && !remainsActiveAdmin)
            {
                var otherAdmins = activeAdminIds.Count(id => id != userId);
                if (otherAdmins == 0)
                {
                    throw new DomainRuleException("LAST_ADMIN_PROTECTED", "Cannot deactivate or demote the last active Branch Head / System Admin.");
                }
            }

            await using (var updCmd = unitOfWork.Connection.CreateCommand())
            {
                updCmd.Transaction = unitOfWork.CurrentTransaction;
                updCmd.CommandText = """
                    UPDATE platform.staff_users
                    SET full_name = @fn, role = @role, is_active = @act
                    WHERE id = @id;
                    """;
                updCmd.Parameters.AddWithValue("fn", fullName.Trim());
                updCmd.Parameters.AddWithValue("role", role);
                updCmd.Parameters.AddWithValue("act", isActive);
                updCmd.Parameters.AddWithValue("id", userId);
                await updCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            // Immediately revoke active sessions whenever deactivated or role changes
            if (!isActive || !string.Equals(existing.Role, role, StringComparison.Ordinal))
            {
                await RevokeAllSessionsForUserInActiveTxAsync(userId, cancellationToken);
            }

            var updated = existing with
            {
                FullName = fullName.Trim(),
                Role = role,
                IsActive = isActive
            };

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "PlatformTenancy",
                isActive ? "UpdateStaffUser" : "DeactivateStaffUser",
                "StaffUser",
                userId.ToString(),
                $"Updated staff account '{existing.Username}': Role '{existing.Role}' -> '{role}', Active {existing.IsActive} -> {isActive}.",
                BeforeState: new { existing.FullName, existing.Role, existing.IsActive },
                AfterState: new { updated.FullName, updated.Role, updated.IsActive }), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return updated;
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<StaffUserDto> UnlockStaffUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.SystemAdmin, CooperativeRoles.BranchHead);
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var existing = await GetStaffUserForUpdateAsync(userId, cancellationToken);
            if (string.Equals(existing.Role, CooperativeRoles.SystemAdmin, StringComparison.Ordinal) &&
                !actor.IsInRole(CooperativeRoles.SystemAdmin))
            {
                throw new ForbiddenOperationException("Only an active System Admin can unlock a System Admin account.");
            }
            await using (var cmd = unitOfWork.Connection.CreateCommand())
            {
                cmd.Transaction = unitOfWork.CurrentTransaction;
                cmd.CommandText = """
                    UPDATE platform.staff_users
                    SET failed_login_count = 0, locked_until_utc = NULL
                    WHERE id = @id;
                    """;
                cmd.Parameters.AddWithValue("id", userId);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            var updated = existing with { FailedLoginCount = 0, LockedUntilUtc = null };
            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "PlatformTenancy",
                "UnlockStaffUser",
                "StaffUser",
                userId.ToString(),
                $"Unlocked staff account '{existing.Username}' (cleared failed login lockout) by '{actor.Username}'."), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return updated;
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<StaffUserDto> ResetStaffPasswordAsync(Guid userId, string temporaryPassword, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.SystemAdmin, CooperativeRoles.BranchHead);
        if (userId == actor.UserId)
        {
            throw new DomainRuleException("SELF_RESET_USE_CHANGE_PASSWORD", "Use your own Security & MFA page to change your own password.");
        }

        if (string.IsNullOrWhiteSpace(temporaryPassword) || temporaryPassword.Length < 8)
        {
            throw new DomainRuleException("WEAK_PASSWORD", "Temporary password must be at least 8 characters long.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var existing = await GetStaffUserForUpdateAsync(userId, cancellationToken);
            if (string.Equals(existing.Role, CooperativeRoles.SystemAdmin, StringComparison.Ordinal) &&
                !actor.IsInRole(CooperativeRoles.SystemAdmin))
            {
                throw new ForbiddenOperationException("Only an active System Admin can reset a System Admin password.");
            }
            var hash = PasswordHasher.HashPassword(temporaryPassword);

            await using (var cmd = unitOfWork.Connection.CreateCommand())
            {
                cmd.Transaction = unitOfWork.CurrentTransaction;
                cmd.CommandText = """
                    UPDATE platform.staff_users
                    SET password_hash = @ph,
                        must_change_password = TRUE,
                        failed_login_count = 0,
                        locked_until_utc = NULL
                    WHERE id = @id;
                    """;
                cmd.Parameters.AddWithValue("ph", hash);
                cmd.Parameters.AddWithValue("id", userId);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await RevokeAllSessionsForUserInActiveTxAsync(userId, cancellationToken);

            var updated = existing with
            {
                MustChangePassword = true,
                FailedLoginCount = 0,
                LockedUntilUtc = null
            };

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "PlatformTenancy",
                "ResetStaffPassword",
                "StaffUser",
                userId.ToString(),
                $"Reset password for '{existing.Username}' with mandatory first-login rotation and revoked all active sessions (by '{actor.Username}')."), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return updated;
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<StaffUserDto> AdminResetStaffMfaAsync(Guid userId, string reason, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.SystemAdmin, CooperativeRoles.BranchHead);
        if (userId == actor.UserId)
        {
            throw new ForbiddenOperationException("Admin MFA reset cannot be performed on your own account. Use the standard MFA disable flow or another administrator.");
        }

        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 4)
        {
            throw new DomainRuleException("MFA_RESET_REASON_REQUIRED", "A documented reason (min 4 characters) is required to perform an administrative MFA reset.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var existing = await GetStaffUserForUpdateAsync(userId, cancellationToken);
            if (string.Equals(existing.Role, CooperativeRoles.SystemAdmin, StringComparison.Ordinal) &&
                !actor.IsInRole(CooperativeRoles.SystemAdmin))
            {
                throw new ForbiddenOperationException("Only an active System Admin can reset MFA on a System Admin account.");
            }
            await using (var cmd = unitOfWork.Connection.CreateCommand())
            {
                cmd.Transaction = unitOfWork.CurrentTransaction;
                cmd.CommandText = """
                    UPDATE platform.staff_users
                    SET totp_enabled = FALSE,
                        totp_secret_base32 = NULL,
                        totp_last_used_step = NULL,
                        totp_recovery_hashes_jsonb = NULL
                    WHERE id = @id;
                    """;
                cmd.Parameters.AddWithValue("id", userId);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await RevokeAllSessionsForUserInActiveTxAsync(userId, cancellationToken);

            var updated = existing with { MfaEnabled = false };
            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "PlatformTenancy",
                "AdminResetStaffMfa",
                "StaffUser",
                userId.ToString(),
                $"Admin MFA reset executed for '{existing.Username}' by '{actor.Username}'. Reason: {reason.Trim()}. All sessions revoked.",
                OverrideUsed: true), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return updated;
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    private async Task<StaffUserDto> GetStaffUserForUpdateAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, username, full_name, role, is_active, must_change_password, failed_login_count, locked_until_utc, created_at_utc, totp_enabled
            FROM platform.staff_users
            WHERE id = @id
            FOR UPDATE;
            """;
        cmd.Parameters.AddWithValue("id", userId);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new NotFoundDomainException($"Staff user '{userId}' was not found.");
        }

        return new StaffUserDto(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetBoolean(4),
            reader.GetBoolean(5),
            reader.GetInt32(6),
            reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7),
            reader.GetFieldValue<DateTimeOffset>(8),
            reader.GetBoolean(9));
    }

    private async Task RevokeAllSessionsForUserInActiveTxAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = "UPDATE platform.sessions SET revoked_at_utc = @now WHERE user_id = @uid AND revoked_at_utc IS NULL;";
        cmd.Parameters.AddWithValue("now", clock.UtcNow);
        cmd.Parameters.AddWithValue("uid", userId);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<StaffUserDto>> ListStaffUsersAsync(CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.SystemAdmin, CooperativeRoles.BranchHead, CooperativeRoles.AuditOversight);
        await unitOfWork.OpenAsync(cancellationToken);

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, username, full_name, role, is_active, must_change_password, failed_login_count, locked_until_utc, created_at_utc, totp_enabled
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
                reader.GetFieldValue<DateTimeOffset>(8),
                reader.GetBoolean(9)));
        }

        return list;
    }

    public async Task<OfficeProfileDto> GetOfficeProfileAsync(CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, cooperative_name, branch_name, cda_registration_no, municipality, province,
                   fiscal_year_start_month, member_id_prefix, member_id_pad_length, member_capacity,
                   onboarding_state, small_branch_override_enabled, cut_off_date, enabled_modules_jsonb::text,
                   cutoff_prepared_by_user_id
            FROM platform.office_profiles
            LIMIT 1;
            """;

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new NotFoundDomainException("Office profile is not initialized. Bootstrap initial administrator first.");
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
            enabledModules,
            reader.IsDBNull(14) ? null : reader.GetGuid(14));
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
            await EnsureDefaultOfficeProfileInActiveTxAsync(cancellationToken);
            var current = await GetOfficeProfileAsync(cancellationToken);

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
            $"Operational financial posting is locked while onboarding is in state '{office.OnboardingState}'. Complete Opening Balance Lock first.");
    }

    public async Task RequireModuleEnabledAsync(string moduleKey, CancellationToken cancellationToken)
    {
        var office = await GetOfficeProfileAsync(cancellationToken);
        if (office.EnabledModules.Count == 0)
        {
            return;
        }

        if (!office.EnabledModules.Contains(moduleKey, StringComparer.OrdinalIgnoreCase))
        {
            throw new DomainRuleException(
                "MODULE_DISABLED",
                $"Cooperative module '{moduleKey}' is currently disabled in Office Profile settings.");
        }
    }

    public async Task<bool> IsSmallBranchOverrideEnabledAsync(CancellationToken cancellationToken)
    {
        var office = await GetOfficeProfileAsync(cancellationToken);
        return office.SmallBranchOverrideEnabled;
    }

    public async Task AdvanceOnboardingStateAsync(
        string targetState,
        DateOnly? cutOffDate,
        CancellationToken cancellationToken,
        Guid? cutoffPreparedByUserId = null)
    {
        var office = await GetOfficeProfileAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            UPDATE platform.office_profiles
            SET onboarding_state = @state,
                cut_off_date = COALESCE(@cutoff, cut_off_date),
                cutoff_prepared_by_user_id = COALESCE(@prep, cutoff_prepared_by_user_id),
                updated_at_utc = @now
            WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("state", targetState);
        cmd.Parameters.AddWithValue("cutoff", (object?)cutOffDate ?? DBNull.Value);
        cmd.Parameters.AddWithValue("prep", (object?)cutoffPreparedByUserId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("now", clock.UtcNow);
        cmd.Parameters.AddWithValue("id", office.Id);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IdempotencyClaimResult> TryClaimIdempotencyAsync(
        string idempotencyKey,
        Guid actorUserId,
        string endpoint,
        string requestHash,
        CancellationToken cancellationToken)
    {
        // Independent pooled connection so the IN_PROGRESS lock commits immediately before inner work runs (eliminates TOCTOU races!)
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        await using (var insCmd = conn.CreateCommand())
        {
            insCmd.CommandText = """
                INSERT INTO platform.idempotency_keys
                    (idempotency_key, actor_user_id, endpoint, request_hash, status, response_status, response_content_type, response_body_text, created_at_utc)
                VALUES
                    (@key, @uid, @ep, @rhash, 'IN_PROGRESS', NULL, 'application/json', NULL, @now)
                ON CONFLICT (idempotency_key, actor_user_id, endpoint) DO NOTHING;
                """;
            insCmd.Parameters.AddWithValue("key", idempotencyKey);
            insCmd.Parameters.AddWithValue("uid", actorUserId);
            insCmd.Parameters.AddWithValue("ep", endpoint);
            insCmd.Parameters.AddWithValue("rhash", requestHash);
            insCmd.Parameters.AddWithValue("now", clock.UtcNow);
            var inserted = await insCmd.ExecuteNonQueryAsync(cancellationToken);
            if (inserted == 1)
            {
                return new IdempotencyClaimResult(IdempotencyClaimStatus.Claimed);
            }
        }

        await using var selCmd = conn.CreateCommand();
        selCmd.CommandText = """
            SELECT request_hash, status, response_status, response_content_type, response_body_text
            FROM platform.idempotency_keys
            WHERE idempotency_key = @key AND actor_user_id = @uid AND endpoint = @ep;
            """;
        selCmd.Parameters.AddWithValue("key", idempotencyKey);
        selCmd.Parameters.AddWithValue("uid", actorUserId);
        selCmd.Parameters.AddWithValue("ep", endpoint);

        await using var reader = await selCmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            // Rare race: previous failed attempt just deleted its IN_PROGRESS row -> retry claim once
            return new IdempotencyClaimResult(IdempotencyClaimStatus.InProgressConflict);
        }

        var existingHash = reader.GetString(0);
        if (!string.Equals(existingHash, requestHash, StringComparison.Ordinal))
        {
            return new IdempotencyClaimResult(IdempotencyClaimStatus.PayloadMismatchConflict);
        }

        var status = reader.GetString(1);
        if (status != "COMPLETED")
        {
            return new IdempotencyClaimResult(IdempotencyClaimStatus.InProgressConflict);
        }

        return new IdempotencyClaimResult(
            IdempotencyClaimStatus.CompletedReplay,
            reader.IsDBNull(2) ? 200 : reader.GetInt32(2),
            reader.IsDBNull(3) ? "application/json" : reader.GetString(3),
            reader.IsDBNull(4) ? string.Empty : reader.GetString(4));
    }

    public async Task CompleteIdempotencyAsync(
        string idempotencyKey,
        Guid actorUserId,
        string endpoint,
        int statusCode,
        string contentType,
        string responseBodyText,
        CancellationToken cancellationToken)
    {
        await using var conn = await dataSource.OpenConnectionAsync(CancellationToken.None);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE platform.idempotency_keys
            SET status = 'COMPLETED',
                response_status = @status,
                response_content_type = @ct,
                response_body_text = @body
            WHERE idempotency_key = @key AND actor_user_id = @uid AND endpoint = @ep AND status = 'IN_PROGRESS';
            """;
        cmd.Parameters.AddWithValue("status", statusCode);
        cmd.Parameters.AddWithValue("ct", contentType);
        cmd.Parameters.AddWithValue("body", responseBodyText);
        cmd.Parameters.AddWithValue("key", idempotencyKey);
        cmd.Parameters.AddWithValue("uid", actorUserId);
        cmd.Parameters.AddWithValue("ep", endpoint);
        await cmd.ExecuteNonQueryAsync(CancellationToken.None);
    }

    public async Task ReleaseIdempotencyClaimAsync(
        string idempotencyKey,
        Guid actorUserId,
        string endpoint,
        CancellationToken cancellationToken)
    {
        await using var conn = await dataSource.OpenConnectionAsync(CancellationToken.None);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            DELETE FROM platform.idempotency_keys
            WHERE idempotency_key = @key AND actor_user_id = @uid AND endpoint = @ep AND status = 'IN_PROGRESS';
            """;
        cmd.Parameters.AddWithValue("key", idempotencyKey);
        cmd.Parameters.AddWithValue("uid", actorUserId);
        cmd.Parameters.AddWithValue("ep", endpoint);
        await cmd.ExecuteNonQueryAsync(CancellationToken.None);
    }

    private async Task<StaffUserDto> InsertStaffUserInternalAsync(
        string username,
        string fullName,
        string password,
        string role,
        bool mustChangePassword,
        CancellationToken cancellationToken)
    {
        var cleanUser = (username ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanUser) || string.IsNullOrWhiteSpace(fullName))
        {
            throw new DomainRuleException("INVALID_STAFF_USER", "Username and full name are required.");
        }

        if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
        {
            throw new DomainRuleException("WEAK_PASSWORD", "Password must be at least 8 characters long.");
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

    private async Task EnsureDefaultOfficeProfileInActiveTxAsync(CancellationToken cancellationToken)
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
