namespace DiCoPro.Modules.Lending.Contracts;

public static class LoanStatuses
{
    public const string Applied = "APPLIED";
    public const string Approved = "APPROVED";
    public const string Active = "ACTIVE";
    public const string PastDue = "PAST_DUE";
    public const string Restructured = "RESTRUCTURED";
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
    DateTimeOffset CreatedAtUtc);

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
    DateTimeOffset RecordedAtUtc);

public sealed record ApplyLoanCommand(
    Guid MemberId,
    string ProductCode,
    decimal PrincipalAmount,
    int? TermMonths,
    string Purpose,
    DateOnly? ApplicationDate = null);

public sealed record LoanDashboardStatsDto(
    int ActiveLoanCount,
    decimal ActiveLoanPrincipal,
    int AppliedLoanCount,
    int ApprovedLoanCount,
    int PastDueInstallmentCount,
    decimal PastDueTotalAmount,
    int PendingPenaltyCount);

public interface ILendingService
{
    Task<LoanDto> ApplyLoanAsync(ApplyLoanCommand command, CancellationToken cancellationToken);
    Task<LoanDto> ApproveLoanAsync(Guid loanId, CancellationToken cancellationToken);
    Task<LoanDto> ReleaseLoanAsync(Guid loanId, Guid cashBankAccountId, DateOnly releaseDate, string? cvRef, CancellationToken cancellationToken);
    Task<LoanPaymentDto> RecordLoanPaymentAsync(Guid loanId, Guid cashBankAccountId, DateOnly businessDate, decimal amount, string? orRef, CancellationToken cancellationToken);
    Task<LoanDto> PostOpeningLoanInActiveTxAsync(
        Guid memberId,
        string loanNo,
        string productCode,
        decimal remainingPrincipal,
        int remainingTermMonths,
        DateOnly cutOffDate,
        Guid journalEntryId,
        CancellationToken cancellationToken);
    Task<LoanDto> GetLoanByIdAsync(Guid loanId, CancellationToken cancellationToken);
    Task<IReadOnlyList<LoanDto>> ListLoansAsync(Guid? memberId, string? status, CancellationToken cancellationToken);
    Task<(IReadOnlyList<LoanDto> Items, int TotalCount)> ListLoansPagedAsync(Guid? memberId, string? status, string? search, int page, int pageSize, CancellationToken cancellationToken);
    Task<IReadOnlyList<LoanInstallmentDto>> GetLoanScheduleAsync(Guid loanId, bool includeSuperseded, CancellationToken cancellationToken);
    Task<IReadOnlyList<LoanPaymentDto>> ListLoanPaymentsAsync(Guid loanId, CancellationToken cancellationToken);
    Task<decimal> GetMemberTotalLoanInterestPaidAsync(Guid memberId, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken);
    Task<int> GetMemberMaxPastDueDaysAsync(Guid memberId, DateOnly asOfDate, CancellationToken cancellationToken);
    Task<bool> LoanNumberExistsAsync(string loanNo, CancellationToken cancellationToken);
    Task<LoanDashboardStatsDto> GetDashboardStatsAsync(DateOnly asOfDate, CancellationToken cancellationToken);
}
