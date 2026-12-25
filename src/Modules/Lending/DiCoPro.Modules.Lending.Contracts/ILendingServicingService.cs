namespace DiCoPro.Modules.Lending.Contracts;

public sealed record PastDueInstallmentDto(
    Guid LoanId,
    string LoanNo,
    Guid MemberId,
    Guid InstallmentId,
    int InstallmentNo,
    DateOnly DueDate,
    int DaysPastDue,
    string AgingBucket,
    decimal UnpaidPrincipal,
    decimal UnpaidInterest,
    decimal UnpaidPenalty,
    decimal TotalOverdueAmount);

public sealed record PenaltyReviewDto(
    Guid Id,
    Guid LoanId,
    Guid InstallmentId,
    DateOnly AsOfDate,
    int DaysPastDue,
    decimal SuggestedAmount,
    decimal? ApprovedAmount,
    string Status,
    string? Reason,
    Guid PreparedByUserId,
    Guid? ApprovedByUserId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? DecidedAtUtc);

public sealed record RestructureLoanCommand(
    Guid LoanId,
    DateOnly RestructureDate,
    int? NewTermMonths,
    decimal? NewMonthlyInterestRate,
    string? InterestMethod,
    string BoardResolutionRef,
    string Reason,
    string? ArrearsMode = null);

public sealed record LoanRestructureDto(
    Guid Id,
    Guid LoanId,
    int RestructureNo,
    DateOnly RestructureDate,
    decimal BalanceBefore,
    decimal NewPrincipalBalance,
    int NewTermMonths,
    decimal NewMonthlyInterestRate,
    string InterestMethod,
    string BoardResolutionRef,
    string Reason,
    Guid SupersedesScheduleVersionId,
    Guid NewScheduleVersionId,
    DateTimeOffset CreatedAtUtc,
    string ArrearsMode = "CASH_FIRST_ONLY",
    decimal WaivedInterest = 0m,
    decimal WaivedPenalty = 0m,
    decimal CapitalizedInterest = 0m,
    decimal CapitalizedPenalty = 0m,
    Guid? JournalEntryId = null);

public interface ILendingServicingService
{
    Task<IReadOnlyList<PastDueInstallmentDto>> GetPastDueMonitorAsync(DateOnly asOfDate, CancellationToken cancellationToken);
    Task<IReadOnlyList<PenaltyReviewDto>> GeneratePenaltySuggestionsAsync(DateOnly asOfDate, CancellationToken cancellationToken);
    Task<IReadOnlyList<PenaltyReviewDto>> ListPenaltyReviewsAsync(string? status, CancellationToken cancellationToken);
    Task<PenaltyReviewDto> DecidePenaltyReviewAsync(Guid reviewId, string decision, decimal? approvedAmount, string reason, CancellationToken cancellationToken);
    Task<LoanRestructureDto> RestructureLoanAsync(RestructureLoanCommand command, CancellationToken cancellationToken);
    Task<IReadOnlyList<LoanRestructureDto>> ListLoanRestructuresAsync(Guid loanId, CancellationToken cancellationToken);
}
