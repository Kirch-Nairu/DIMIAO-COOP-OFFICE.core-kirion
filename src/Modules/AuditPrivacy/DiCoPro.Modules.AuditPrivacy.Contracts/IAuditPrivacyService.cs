namespace DiCoPro.Modules.AuditPrivacy.Contracts;

public sealed record AuditEventRecord(
    Guid Id,
    DateTimeOffset OccurredAtUtc,
    DateOnly BusinessDate,
    string ModuleName,
    string ActionName,
    Guid? ActorUserId,
    string ActorUsername,
    string ActorRole,
    string EntityType,
    string EntityId,
    string? ReferenceNo,
    string? BoardResolutionRef,
    bool OverrideUsed,
    string Summary,
    string? BeforeJson,
    string? AfterJson);

public sealed record WriteAuditEventCommand(
    string ModuleName,
    string ActionName,
    string EntityType,
    string EntityId,
    string Summary,
    string? ReferenceNo = null,
    string? BoardResolutionRef = null,
    bool OverrideUsed = false,
    object? BeforeState = null,
    object? AfterState = null);

public sealed record PiiAccessLogRecord(
    Guid Id,
    DateTimeOffset OccurredAtUtc,
    Guid ActorUserId,
    string ActorUsername,
    string ActorRole,
    string AccessScope,
    Guid? MemberId,
    string Reason);

public sealed record WritePiiAccessCommand(
    string AccessScope,
    Guid? MemberId,
    string Reason);

public sealed record BackupRunRecord(
    Guid Id,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    string BackupType,
    string FilePath,
    string? Sha256Hash,
    bool Verified,
    string Status,
    string? Notes);

public interface IAuditPrivacyService
{
    Task<Guid> WriteAuditEventAsync(WriteAuditEventCommand command, CancellationToken cancellationToken);
    Task<Guid> WritePiiAccessAsync(WritePiiAccessCommand command, CancellationToken cancellationToken);
    Task<Guid> RecordBackupRunAsync(
        string backupType,
        string filePath,
        string? sha256Hash,
        bool verified,
        string status,
        string? notes,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<AuditEventRecord>> GetRecentAuditEventsAsync(int limit, CancellationToken cancellationToken);
    Task<IReadOnlyList<PiiAccessLogRecord>> GetRecentPiiAccessLogsAsync(int limit, CancellationToken cancellationToken);
    Task<IReadOnlyList<BackupRunRecord>> GetRecentBackupRunsAsync(int limit, CancellationToken cancellationToken);
}
