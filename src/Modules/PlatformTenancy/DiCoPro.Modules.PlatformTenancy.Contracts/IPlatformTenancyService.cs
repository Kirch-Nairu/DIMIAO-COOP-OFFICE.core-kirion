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
    IReadOnlyList<string> EnabledModules);

public sealed record StaffUserDto(
    Guid Id,
    string Username,
    string FullName,
    string Role,
    bool IsActive,
    bool MustChangePassword,
    int FailedLoginCount,
    DateTimeOffset? LockedUntilUtc,
    DateTimeOffset CreatedAtUtc);

public sealed record IdempotencyReplayResult(
    bool AlreadyProcessed,
    int? StatusCode,
    string? ResponseBodyJson);

public interface IPlatformTenancyService
{
    Task<OfficeProfileDto> GetOfficeProfileAsync(CancellationToken cancellationToken);
    Task RequireLiveOrPilotAllowedAsync(bool allowPilot, CancellationToken cancellationToken);
    Task<bool> IsSmallBranchOverrideEnabledAsync(CancellationToken cancellationToken);
    Task AdvanceOnboardingStateAsync(string targetState, DateOnly? cutOffDate, CancellationToken cancellationToken);
    Task<AuthenticatedActor?> ValidateSessionTokenAsync(string rawSessionToken, CancellationToken cancellationToken);
    Task<IdempotencyReplayResult> CheckIdempotencyAsync(
        string idempotencyKey,
        Guid actorUserId,
        string endpoint,
        string requestHash,
        CancellationToken cancellationToken);
    Task SaveIdempotencyResponseAsync(
        string idempotencyKey,
        Guid actorUserId,
        string endpoint,
        string requestHash,
        int statusCode,
        string responseBodyJson,
        CancellationToken cancellationToken);
}
