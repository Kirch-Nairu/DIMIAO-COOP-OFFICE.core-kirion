using DiCoPro.BuildingBlocks;

namespace DiCoPro.Modules.PlatformTenancy.Contracts;

public static class OnboardingStates
{
    public const string Step1OfficeProfile = "STEP1_OFFICE_PROFILE";
    public const string Step2Modules = "STEP2_MODULES";
    public const string Step3PolicySeed = "STEP3_POLICY_SEED";
    public const string Step4CoaPosting = "STEP4_COA_POSTING";
    public const string Step5StaffRoles = "STEP5_STAFF_ROLES";
    public const string Step6aPilotImport = "STEP6A_PILOT_IMPORT";
    public const string Step6bCutoffImport = "STEP6B_CUTOFF_IMPORT";
    public const string Step6cParityLock = "STEP6C_PARITY_LOCK";
    public const string LiveOperations = "LIVE_OPERATIONS";
}

public sealed record OfficeProfileDto(
    Guid Id,
    string CooperativeName,
    string BranchName,
    string CdaRegistrationNo,
    string Municipality,
    string Province,
    int FiscalYearStartMonth,
    string MemberIdPrefix,
    int MemberIdPadLength,
    int MemberCapacity,
    string OnboardingState,
    bool SmallBranchOverrideEnabled,
    DateOnly? CutOffDate,
    IReadOnlyList<string> EnabledModules,
    Guid? CutoffPreparedByUserId = null);

public sealed record StaffUserDto(
    Guid Id,
    string Username,
    string FullName,
    string Role,
    bool IsActive,
    bool MustChangePassword,
    int FailedLoginCount,
    DateTimeOffset? LockedUntilUtc,
    DateTimeOffset CreatedAtUtc,
    bool MfaEnabled = false);

public enum IdempotencyClaimStatus
{
    Claimed = 0,
    CompletedReplay = 1,
    InProgressConflict = 2,
    PayloadMismatchConflict = 3
}

public sealed record IdempotencyClaimResult(
    IdempotencyClaimStatus Status,
    int? ResponseStatusCode = null,
    string? ResponseContentType = null,
    string? ResponseBodyText = null);

public interface IPlatformTenancyService
{
    Task<OfficeProfileDto> GetOfficeProfileAsync(CancellationToken cancellationToken);
    Task RequireLiveOrPilotAllowedAsync(bool allowPilot, CancellationToken cancellationToken);
    Task RequireModuleEnabledAsync(string moduleKey, CancellationToken cancellationToken);
    Task<bool> IsSmallBranchOverrideEnabledAsync(CancellationToken cancellationToken);
    Task AdvanceOnboardingStateAsync(string targetState, DateOnly? cutOffDate, CancellationToken cancellationToken, Guid? cutoffPreparedByUserId = null);
    Task<AuthenticatedActor?> ValidateSessionTokenAsync(string rawSessionToken, CancellationToken cancellationToken);
    Task ChangeOwnPasswordAsync(string currentPassword, string newPassword, CancellationToken cancellationToken);
    Task VerifyCurrentUserPasswordAsync(string currentPassword, CancellationToken cancellationToken);

    Task<IdempotencyClaimResult> TryClaimIdempotencyAsync(
        string idempotencyKey,
        Guid actorUserId,
        string endpoint,
        string requestHash,
        CancellationToken cancellationToken);

    Task CompleteIdempotencyAsync(
        string idempotencyKey,
        Guid actorUserId,
        string endpoint,
        int statusCode,
        string contentType,
        string responseBodyText,
        CancellationToken cancellationToken);

    Task ReleaseIdempotencyClaimAsync(
        string idempotencyKey,
        Guid actorUserId,
        string endpoint,
        CancellationToken cancellationToken);
}
