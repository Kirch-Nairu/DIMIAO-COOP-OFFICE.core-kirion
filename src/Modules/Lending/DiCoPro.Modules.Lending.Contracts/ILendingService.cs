namespace DiCoPro.Modules.Lending.Contracts;

public static class LoanStatuses
{
    public const string Applied = "APPLIED";
    public const string Approved = "APPROVED";
    public const string Active = "ACTIVE";
    public const string PastDue = "PAST_DUE";
    public const string Restructured = "RESTRUCTURED";
    public const string UnderCollection = "UNDER_COLLECTION";
    public const string WrittenOff = "WRITTEN_OFF";
    public const string PaidOff = "PAID_OFF";
    public const string Rejected = "REJECTED";
}

public sealed record LoanDto(
    Guid Id,
    string LoanNo,
    Guid MemberId,
    string ProductCode,
    Guid PolicyVersionId,
    string Purpose,
    decimal PrincipalAmount,
    decimal ServiceChargeAmount,
    decimal SavingsRetentionAmount,
    decimal CbuRetentionAmount,
    decimal NetProceedsAmount,
    string InterestMethod,
    decimal MonthlyInterestRate,
    int TermMonths,
    decimal RemainingPrincipal,
    int RestructureCount,
    string Status,
    DateOnly ApplicationDate,
    DateOnly? ReleaseDate,
    DateOnly? MaturityDate,
    Guid? ReleaseJournalEntryId,
    DateTimeOffset CreatedAtUtc,
    string? PnRef = null,
    IReadOnlyList<string>? CoMakers = null,
    string? CollateralNotes = null,
    string? PaymentMethod = null,
    decimal OtherCharges = 0m,
    DateOnly? LastFollowUpDate = null,
    string? FollowUpNotes = null);

public sealed record LoanInstallmentDto(
    Guid Id,
    Guid LoanId,
    Guid ScheduleVersionId,
    int InstallmentNo,
    DateOnly DueDate,
    decimal PrincipalDue,
    decimal InterestDue,
    decimal PrincipalPaid,
    decimal InterestPaid,
    decimal PenaltyAssessed,
    decimal PenaltyPaid,
    bool IsSuperseded);

public sealed record LoanPaymentDto(
    Guid Id,
    string ReferenceNo,
    Guid LoanId,
    Guid MemberId,
    Guid CashBankAccountId,
    DateOnly BusinessDate,
    decimal AmountReceived,
    decimal PenaltyAllocated,
    decimal InterestAllocated,
    decimal PrincipalAllocated,
    string? OrRef,
    Guid? JournalEntryId,
    DateTimeOffset RecordedAtUtc,
    bool IsReversed = false);

public sealed record ApplyLoanCommand(
    Guid MemberId,
    string ProductCode,
    decimal PrincipalAmount,
    int? TermMonths,
    string Purpose,
    DateOnly? ApplicationDate = null,
    IReadOnlyList<string>? CoMakers = null,
    string? CollateralNotes = null,
    string? PaymentMethod = null,
    decimal OtherCharges = 0m);

public sealed record EarlyPayoffQuoteDto(
    Guid LoanId,
    string LoanNo,
    DateOnly PayoffDate,
    string EarlyPayoffMode,
    decimal RemainingPrincipal,
    decimal AccruedInterestDue,
    decimal UnearnedInterestRebated,
    decimal UnpaidPenalties,
    decimal TotalPayoffAmount);

public sealed record LoanPaymentReversalRequestDto(
    Guid Id,
    Guid PaymentId,
    Guid LoanId,
    DateOnly BusinessDate,
    string Reason,
    string Status,
    Guid PreparedByUserId,
    Guid? ApprovedByUserId,
    Guid? ReversalJournalEntryId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? DecidedAtUtc);

public sealed record LoanDashboardStatsDto(
    int ActiveLoanCount,
    decimal ActiveLoanPrincipal,
    int AppliedLoanCount,
    int ApprovedLoanCount,
    int PastDueInstallmentCount,
    decimal PastDueTotalAmount,
    int PendingPenaltyCount);

/// <summary>
/// Acyclic read-only lookup for CapitalDeposits to inspect member loan obligations and held savings retentions
/// without introducing a DI circular dependency with ILendingService.
/// </summary>
public interface IMemberLoanObligationLookup
{
    Task<decimal> GetMemberActiveLoanPrincipalAsync(Guid memberId, CancellationToken cancellationToken);
    Task<decimal> GetMemberHeldSavingsRetentionAmountAsync(Guid memberId, CancellationToken cancellationToken);
}

public sealed record LoanDebtOffsetAllocationResult(
    LoanDto UpdatedLoan,
    decimal PenaltyApplied,
    decimal InterestApplied,
    decimal PrincipalApplied);

public interface ILendingService
{
    Task<LoanDto> ApplyLoanAsync(ApplyLoanCommand command, CancellationToken cancellationToken);
    Task<LoanDto> ApproveLoanAsync(Guid loanId, CancellationToken cancellationToken);
    Task<LoanDto> RejectLoanAsync(Guid loanId, string reason, CancellationToken cancellationToken);
    Task<LoanDto> ReleaseLoanAsync(Guid loanId, Guid cashBankAccountId, DateOnly releaseDate, string? cvRef, CancellationToken cancellationToken, string? pnRef = null);
    Task<LoanPaymentDto> RecordLoanPaymentAsync(Guid loanId, Guid cashBankAccountId, DateOnly businessDate, decimal amount, string? orRef, CancellationToken cancellationToken);
    Task<EarlyPayoffQuoteDto> GetEarlyPayoffQuoteAsync(Guid loanId, DateOnly payoffDate, CancellationToken cancellationToken);
    Task<LoanPaymentDto> SettleEarlyFullPayoffAsync(Guid loanId, Guid cashBankAccountId, DateOnly payoffDate, string? orRef, CancellationToken cancellationToken);
    Task<LoanDto> MarkLoanUnderCollectionAsync(Guid loanId, string? notes, CancellationToken cancellationToken);
    Task<LoanDto> UpdateLoanFollowUpAsync(Guid loanId, DateOnly followUpDate, string notes, CancellationToken cancellationToken);
    Task<LoanDto> WriteOffLoanAsync(Guid loanId, DateOnly businessDate, string boardResolutionRef, string reason, CancellationToken cancellationToken);
    Task<LoanPaymentReversalRequestDto> RequestLoanPaymentReversalAsync(Guid loanId, Guid paymentId, DateOnly businessDate, string reason, CancellationToken cancellationToken);
    Task<LoanPaymentReversalRequestDto> ApproveLoanPaymentReversalAsync(Guid loanId, Guid paymentId, CancellationToken cancellationToken);
    Task<IReadOnlyList<LoanPaymentReversalRequestDto>> ListLoanPaymentReversalsAsync(string? status, CancellationToken cancellationToken);
    Task<LoanDebtOffsetAllocationResult> ApplyCapitalDebtOffsetInActiveTxAsync(Guid loanId, decimal offsetAmount, DateOnly businessDate, CancellationToken cancellationToken);
    Task<LoanDto> PostOpeningLoanInActiveTxAsync(
        Guid memberId,
        string loanNo,
        string productCode,
        decimal remainingPrincipal,
        int remainingTermMonths,
        DateOnly cutOffDate,
        Guid journalEntryId,
        CancellationToken cancellationToken,
        decimal? monthlyInterestRateOverride = null);
    Task<LoanDto> GetLoanByIdAsync(Guid loanId, CancellationToken cancellationToken);
    Task<IReadOnlyList<LoanDto>> ListLoansAsync(Guid? memberId, string? status, CancellationToken cancellationToken);
    Task<(IReadOnlyList<LoanDto> Items, int TotalCount)> ListLoansPagedAsync(Guid? memberId, string? status, string? search, int page, int pageSize, CancellationToken cancellationToken);
    Task<IReadOnlyList<LoanInstallmentDto>> GetLoanScheduleAsync(Guid loanId, bool includeSuperseded, CancellationToken cancellationToken);
    Task<IReadOnlyList<LoanPaymentDto>> ListLoanPaymentsAsync(Guid loanId, CancellationToken cancellationToken);
    Task<LoanPaymentDto?> FindLoanPaymentByIdAsync(Guid paymentId, CancellationToken cancellationToken);
    Task<decimal> GetMemberTotalLoanInterestPaidAsync(Guid memberId, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken);
    Task<int> GetMemberMaxPastDueDaysAsync(Guid memberId, DateOnly asOfDate, CancellationToken cancellationToken);
    Task<bool> LoanNumberExistsAsync(string loanNo, CancellationToken cancellationToken);
    Task<LoanDashboardStatsDto> GetDashboardStatsAsync(DateOnly asOfDate, CancellationToken cancellationToken);
}
