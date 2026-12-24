using System.Text.Json;
using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AuditPrivacy.Contracts;
using NpgsqlTypes;

namespace DiCoPro.Modules.AuditPrivacy.Infrastructure;

public sealed class AuditPrivacyService(
    IUnitOfWork unitOfWork,
    IBusinessClock clock,
    IActorContext actorContext) : IAuditPrivacyService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<Guid> WriteAuditEventAsync(WriteAuditEventCommand command, CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        var id = Guid.NewGuid();
        var actor = actorContext.Current;
        var beforeJson = command.BeforeState is null ? null : JsonSerializer.Serialize(command.BeforeState, JsonOptions);
        var afterJson = command.AfterState is null ? null : JsonSerializer.Serialize(command.AfterState, JsonOptions);

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            INSERT INTO audit.audit_events
                (id, occurred_at_utc, business_date, module_name, action_name, actor_user_id, actor_username, actor_role,
                 entity_type, entity_id, reference_no, board_resolution_ref, override_used, summary, before_jsonb, after_jsonb)
            VALUES
                (@id, @occurred, @bdate, @mod, @act, @uid, @uname, @urole,
                 @etype, @eid, @refno, @brref, @override, @summary, @before, @after);
            """;
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("occurred", clock.UtcNow);
        cmd.Parameters.AddWithValue("bdate", clock.BusinessDate);
        cmd.Parameters.AddWithValue("mod", command.ModuleName);
        cmd.Parameters.AddWithValue("act", command.ActionName);
        cmd.Parameters.AddWithValue("uid", (object?)actor?.UserId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("uname", actor?.Username ?? "system");
        cmd.Parameters.AddWithValue("urole", actor?.Role ?? "System");
        cmd.Parameters.AddWithValue("etype", command.EntityType);
        cmd.Parameters.AddWithValue("eid", command.EntityId);
        cmd.Parameters.AddWithValue("refno", (object?)command.ReferenceNo ?? DBNull.Value);
        cmd.Parameters.AddWithValue("brref", (object?)command.BoardResolutionRef ?? DBNull.Value);
        cmd.Parameters.AddWithValue("override", command.OverrideUsed);
        cmd.Parameters.AddWithValue("summary", command.Summary);
        cmd.Parameters.Add(new Npgsql.NpgsqlParameter("before", NpgsqlDbType.Jsonb) { Value = (object?)beforeJson ?? DBNull.Value });
        cmd.Parameters.Add(new Npgsql.NpgsqlParameter("after", NpgsqlDbType.Jsonb) { Value = (object?)afterJson ?? DBNull.Value });

        await cmd.ExecuteNonQueryAsync(cancellationToken);
        return id;
    }

    public async Task<Guid> WritePiiAccessAsync(WritePiiAccessCommand command, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);
        var id = Guid.NewGuid();

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            INSERT INTO audit.pii_access_logs
                (id, occurred_at_utc, actor_user_id, actor_username, actor_role, access_scope, member_id, reason)
            VALUES
                (@id, @occurred, @uid, @uname, @urole, @scope, @mid, @reason);
            """;
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("occurred", clock.UtcNow);
        cmd.Parameters.AddWithValue("uid", actor.UserId);
        cmd.Parameters.AddWithValue("uname", actor.Username);
        cmd.Parameters.AddWithValue("urole", actor.Role);
        cmd.Parameters.AddWithValue("scope", command.AccessScope);
        cmd.Parameters.AddWithValue("mid", (object?)command.MemberId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("reason", command.Reason);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
        return id;
    }

    public async Task<Guid> RecordBackupRunAsync(
        string backupType,
        string filePath,
        string? sha256Hash,
        bool verified,
        string status,
        string? notes,
        CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        var id = Guid.NewGuid();
        var now = clock.UtcNow;

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            INSERT INTO audit.backup_runs
                (id, started_at_utc, completed_at_utc, backup_type, file_path, sha256_hash, verified, status, notes)
            VALUES
                (@id, @started, @completed, @btype, @path, @hash, @verified, @status, @notes);
            """;
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("started", now);
        cmd.Parameters.AddWithValue("completed", now);
        cmd.Parameters.AddWithValue("btype", backupType);
        cmd.Parameters.AddWithValue("path", filePath);
        cmd.Parameters.AddWithValue("hash", (object?)sha256Hash ?? DBNull.Value);
        cmd.Parameters.AddWithValue("verified", verified);
        cmd.Parameters.AddWithValue("status", status);
        cmd.Parameters.AddWithValue("notes", (object?)notes ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
        return id;
    }

    public async Task<IReadOnlyList<AuditEventRecord>> GetRecentAuditEventsAsync(int limit, CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.AuditOversight, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin, CooperativeRoles.Bookkeeper);
        await unitOfWork.OpenAsync(cancellationToken);

        var clamped = Math.Clamp(limit, 1, 500);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, occurred_at_utc, business_date, module_name, action_name, actor_user_id, actor_username, actor_role,
                   entity_type, entity_id, reference_no, board_resolution_ref, override_used, summary,
                   before_jsonb::text, after_jsonb::text
            FROM audit.audit_events
            ORDER BY occurred_at_utc DESC
            LIMIT @limit;
            """;
        cmd.Parameters.AddWithValue("limit", clamped);

        var list = new List<AuditEventRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new AuditEventRecord(
                reader.GetGuid(0),
                reader.GetFieldValue<DateTimeOffset>(1),
                reader.GetFieldValue<DateOnly>(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetGuid(5),
                reader.GetString(6),
                reader.GetString(7),
                reader.GetString(8),
                reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetString(11),
                reader.GetBoolean(12),
                reader.GetString(13),
                reader.IsDBNull(14) ? null : reader.GetString(14),
                reader.IsDBNull(15) ? null : reader.GetString(15)));
        }

        return list;
    }

    public async Task<IReadOnlyList<PiiAccessLogRecord>> GetRecentPiiAccessLogsAsync(int limit, CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.AuditOversight, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await unitOfWork.OpenAsync(cancellationToken);

        var clamped = Math.Clamp(limit, 1, 500);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, occurred_at_utc, actor_user_id, actor_username, actor_role, access_scope, member_id, reason
            FROM audit.pii_access_logs
            ORDER BY occurred_at_utc DESC
            LIMIT @limit;
            """;
        cmd.Parameters.AddWithValue("limit", clamped);

        var list = new List<PiiAccessLogRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new PiiAccessLogRecord(
                reader.GetGuid(0),
                reader.GetFieldValue<DateTimeOffset>(1),
                reader.GetGuid(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetGuid(6),
                reader.GetString(7)));
        }

        return list;
    }

    public async Task<IReadOnlyList<BackupRunRecord>> GetRecentBackupRunsAsync(int limit, CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.AuditOversight, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await unitOfWork.OpenAsync(cancellationToken);

        var clamped = Math.Clamp(limit, 1, 200);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, started_at_utc, completed_at_utc, backup_type, file_path, sha256_hash, verified, status, notes
            FROM audit.backup_runs
            ORDER BY started_at_utc DESC
            LIMIT @limit;
            """;
        cmd.Parameters.AddWithValue("limit", clamped);

        var list = new List<BackupRunRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new BackupRunRecord(
                reader.GetGuid(0),
                reader.GetFieldValue<DateTimeOffset>(1),
                reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetBoolean(6),
                reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8)));
        }

        return list;
    }
}
