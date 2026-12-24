namespace DiCoPro.Modules.Membership.Contracts;

public static class MembershipTypes
{
    public const string Regular = "REGULAR";
    public const string Associate = "ASSOCIATE";
}

public static class MembershipStatuses
{
    public const string Active = "ACTIVE";
    public const string Inactive = "INACTIVE";
    public const string Suspended = "SUSPENDED";
    public const string Withdrawn = "WITHDRAWN";
    public const string Deceased = "DECEASED";
}

public sealed record RegisterMemberCommand(
    string? MemberCode,
    string FirstName,
    string? MiddleName,
    string LastName,
    string? Suffix,
    string MembershipType,
    string MembershipStatus,
    DateOnly DateJoined,
    DateOnly? Birthdate = null,
    string? Sex = null,
    string? CivilStatus = null,
    string? Address = null,
    string? Municipality = null,
    string? Province = null,
    string? ContactNumber = null,
    string? Email = null,
    bool NcfrsRegistered = false,
    string? NcfrsNumber = null,
    bool IsCoconutFarmer = false,
    bool IsRiceFarmer = false,
    decimal? FarmAreaHectares = null,
    string? FarmLocation = null,
    string? EmergencyContact = null,
    string? EmergencyContactNo = null,
    string? Occupation = null,
    string? SpouseNextOfKin = null);

public sealed record MemberSummaryDto(
    Guid Id,
    string MemberCode,
    string FullName,
    string MembershipType,
    string MembershipStatus,
    DateOnly DateJoined,
    string? Municipality,
    string? Province,
    string? MaskedContactNumber,
    bool NcfrsRegistered,
    string? MaskedNcfrsNumber,
    bool IsCoconutFarmer,
    bool IsRiceFarmer,
    decimal? FarmAreaHectares);

public sealed record MemberProfileDto(
    Guid Id,
    string MemberCode,
    string FirstName,
    string? MiddleName,
    string LastName,
    string? Suffix,
    string FullName,
    string MembershipType,
    string MembershipStatus,
    DateOnly DateJoined,
    DateOnly? Birthdate,
    string? Sex,
    string? CivilStatus,
    string? Address,
    string? Municipality,
    string? Province,
    string? ContactNumber,
    string? Email,
    bool NcfrsRegistered,
    string? NcfrsNumber,
    bool IsCoconutFarmer,
    bool IsRiceFarmer,
    decimal? FarmAreaHectares,
    string? FarmLocation,
    string? EmergencyContact,
    string? EmergencyContactNo,
    string? Occupation,
    string? SpouseNextOfKin,
    bool PiiUnmasked);

public sealed record SeminarRecordDto(
    Guid Id,
    Guid MemberId,
    string SeminarTitle,
    string SeminarCategory,
    DateOnly SeminarDate,
    decimal Hours,
    string? Venue,
    DateTimeOffset RecordedAtUtc);

public sealed record MemberActivityDto(
    Guid Id,
    Guid MemberId,
    DateOnly ActivityDate,
    string ActivityType,
    string Description,
    DateTimeOffset RecordedAtUtc);

public sealed record MigsAdvisoryDto(
    Guid MemberId,
    string MemberCode,
    bool IsGoodStanding,
    string StatusLabel,
    int SeminarsAttendedCurrentYear,
    decimal EvaluatedCbuBalance,
    int EvaluatedPastDueDays,
    IReadOnlyList<string> Findings);

public interface IMembershipService
{
    Task<MemberSummaryDto> RegisterMemberAsync(RegisterMemberCommand command, CancellationToken cancellationToken);
    Task<MemberSummaryDto> RegisterMemberInActiveTxAsync(RegisterMemberCommand command, CancellationToken cancellationToken);
    Task<IReadOnlyList<MemberSummaryDto>> ListMembersAsync(string? search, string? status, int limit, CancellationToken cancellationToken);
    Task<MemberProfileDto> GetMemberProfileAsync(Guid memberId, bool includeUnmaskedPii, string? piiAccessReason, CancellationToken cancellationToken);
    Task<MemberSummaryDto> GetMemberSummaryByIdAsync(Guid memberId, CancellationToken cancellationToken);
    Task<MemberSummaryDto?> FindMemberSummaryByCodeAsync(string memberCode, CancellationToken cancellationToken);
    Task<SeminarRecordDto> RecordSeminarAsync(Guid memberId, string title, string category, DateOnly seminarDate, decimal hours, string? venue, CancellationToken cancellationToken);
    Task<IReadOnlyList<SeminarRecordDto>> ListMemberSeminarsAsync(Guid memberId, CancellationToken cancellationToken);
    Task<MemberActivityDto> RecordActivityAsync(Guid memberId, DateOnly activityDate, string activityType, string description, CancellationToken cancellationToken);
    Task<IReadOnlyList<MemberActivityDto>> ListMemberActivitiesAsync(Guid memberId, CancellationToken cancellationToken);
    Task<MigsAdvisoryDto> EvaluateMigsAdvisoryAsync(Guid memberId, decimal paidUpCbuBalance, int maxPastDueDays, CancellationToken cancellationToken);
    Task<int> CountMembersAsync(CancellationToken cancellationToken);
}
