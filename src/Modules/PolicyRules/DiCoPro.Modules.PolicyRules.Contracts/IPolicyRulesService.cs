namespace DiCoPro.Modules.PolicyRules.Contracts;

public static class PolicyDomains
{
    public const string LoanProduct = "LOAN_PRODUCT";
    public const string PostingRule = "POSTING_RULE";
    public const string ApprovalMatrix = "APPROVAL_MATRIX";
    public const string MigsRule = "MIGS_RULE";
    public const string ControlledList = "CONTROLLED_LIST";
    public const string CatalogPricing = "CATALOG_PRICING";
    public const string OperatingToggles = "OPERATING_TOGGLES";
}

public static class PolicyTiers
{
    public const string Tier1Operational = "TIER_1_OPERATIONAL";
    public const string Tier2Financial = "TIER_2_FINANCIAL";
}

public static class InterestMethods
{
    public const string FlatAddOn = "FLAT_ADD_ON";
    public const string DiminishingBalance = "DIMINISHING_BALANCE";
}

public sealed record LoanProductPolicyPayload(
    string ProductCode,
    string ProductName,
    string InterestMethod,
    decimal MonthlyInterestRate,
    int StandardTermMonths,
    decimal ServiceChargeRate,
    decimal SavingsRetentionRate,
    decimal CbuRetentionRate,
    decimal MonthlyPenaltyRate,
    decimal MaturityDefaultPenaltyRate,
    decimal RestructureMonthlyInterestRate,
    int RestructureTermMonths,
    int MaxRestructures,
    IReadOnlyList<string> PaymentAllocationOrder);

public sealed record OperatingTogglesPayload(
    bool StageOperationalJournalsAsDraft,
    bool IncludeLoanInterestInPatronage,
    bool RequireManualPenaltyReview);

public sealed record ApprovalMatrixPayload(
    decimal HighValueDisbursementThreshold,
    decimal HighValueLoanThreshold,
    bool RequireMakerCheckerOnWithdrawals);

public sealed record MigsPolicyPayload(
    decimal MinimumPaidUpCbu,
    int MaxAllowedPastDueDays,
    int MinimumSeminarsPerYear,
    bool RequireActiveMembership);

public sealed record PolicyVersionDto(
    Guid Id,
    string PolicyDomain,
    string PolicyKey,
    string Tier,
    int VersionNo,
    DateOnly EffectiveFrom,
    string Status,
    string? BoardResolutionRef,
    Guid PreparedByUserId,
    Guid? ApprovedByUserId,
    bool SmallBranchOverrideUsed,
    DateTimeOffset? DryRunPassedAtUtc,
    Guid? RollbackFromVersionId,
    string PayloadJson,
    DateTimeOffset CreatedAtUtc);

public sealed record DryRunJournalLinePreview(
    string AccountLabel,
    decimal Debit,
    decimal Credit);

public sealed record PolicyDryRunPreviewDto(
    bool IsValid,
    IReadOnlyList<string> Errors,
    decimal SamplePrincipal,
    decimal SampleServiceCharge,
    decimal SampleSavingsRetention,
    decimal SampleCbuRetention,
    decimal SampleNetProceeds,
    decimal SampleMonthlyAmortization,
    decimal TotalDebits,
    decimal TotalCredits,
    IReadOnlyList<DryRunJournalLinePreview> JournalPreview);

public interface IPolicyRulesService
{
    Task<(PolicyVersionDto Version, LoanProductPolicyPayload Payload)> GetActiveLoanProductPolicyAsync(
        string productCode,
        DateOnly businessDate,
        CancellationToken cancellationToken);
    Task<OperatingTogglesPayload> GetOperatingTogglesAsync(CancellationToken cancellationToken);
    Task<ApprovalMatrixPayload> GetApprovalMatrixAsync(CancellationToken cancellationToken);
    Task<MigsPolicyPayload> GetMigsPolicyAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<PolicyVersionDto>> ListPoliciesAsync(string? domain, CancellationToken cancellationToken);
}
