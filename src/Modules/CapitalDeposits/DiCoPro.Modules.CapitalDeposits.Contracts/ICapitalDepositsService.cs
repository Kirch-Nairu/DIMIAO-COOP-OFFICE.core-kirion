namespace DiCoPro.Modules.CapitalDeposits.Contracts;

public static class CapitalAccountTypes
{
    public const string Cbu = "CBU";
    public const string Savings = "SAVINGS";
}

public sealed record CapitalAccountDto(
    Guid Id,
    Guid MemberId,
    string AccountType,
    decimal CurrentBalance,
    DateTimeOffset UpdatedAtUtc);

public sealed record CapitalLedgerEntryDto(
    Guid Id,
    string ReferenceNo,
    Guid AccountId,
    Guid MemberId,
    string AccountType,
    DateOnly BusinessDate,
    string EntryType,
    decimal Amount,
    decimal RunningBalance,
    string? OrCvRef,
    string SourceModule,
    string SourceEventId,
    Guid? JournalEntryId,
    DateTimeOffset RecordedAtUtc);

public sealed record WithdrawalRequestDto(
    Guid Id,
    Guid AccountId,
    Guid MemberId,
    string AccountType,
    Guid CashBankAccountId,
    decimal Amount,
    DateOnly BusinessDate,
    string? CvRef,
    string Reason,
    string Status,
    Guid PreparedByUserId,
    Guid? ApprovedByUserId,
    Guid? JournalEntryId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? DecidedAtUtc,
    string? BoardResolutionRef = null);

public sealed record MemberCapitalBalanceRowDto(
    Guid MemberId,
    string MemberCode,
    string FullName,
    string MembershipStatus,
    decimal CbuBalance,
    decimal SavingsBalance,
    decimal TotalBalance);

public sealed record CapitalReversalRequestDto(
    Guid Id,
    Guid EntryId,
    Guid MemberId,
    string AccountType,
    DateOnly BusinessDate,
    string Reason,
    string Status,
    Guid PreparedByUserId,
    Guid? ApprovedByUserId,
    Guid? ReversalJournalEntryId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? DecidedAtUtc);

public sealed record CapitalDashboardStatsDto(
    decimal TotalCbuBalance,
    decimal TotalSavingsBalance,
    int PendingWithdrawalCount);

public interface ICapitalDepositsService
{
    Task<CapitalLedgerEntryDto> RecordDepositAsync(
        Guid memberId,
        string accountType,
        Guid cashBankAccountId,
        DateOnly businessDate,
        decimal amount,
        string? orRef,
        string? remarks,
        CancellationToken cancellationToken);

    Task<WithdrawalRequestDto> RequestWithdrawalAsync(
        Guid memberId,
        string accountType,
        Guid cashBankAccountId,
        DateOnly businessDate,
        decimal amount,
        string? cvRef,
        string reason,
        CancellationToken cancellationToken,
        string? boardResolutionRef = null);

    Task<WithdrawalRequestDto> ApproveWithdrawalAsync(Guid withdrawalRequestId, CancellationToken cancellationToken);
    Task<WithdrawalRequestDto> RejectWithdrawalAsync(Guid withdrawalRequestId, string reason, CancellationToken cancellationToken);

    Task<CapitalLedgerEntryDto> RecordAdjustmentAsync(
        Guid memberId,
        string accountType,
        DateOnly businessDate,
        string direction,
        decimal amount,
        Guid counterAccountId,
        string boardResolutionRef,
        string reason,
        CancellationToken cancellationToken);

    Task<CapitalLedgerEntryDto> DebitForDebtOffsetInActiveTxAsync(
        Guid memberId,
        string accountType,
        DateOnly businessDate,
        decimal amount,
        string sourceEventId,
        Guid journalEntryId,
        string referenceNo,
        CancellationToken cancellationToken);

    Task<CapitalReversalRequestDto> RequestDepositReversalAsync(Guid entryId, DateOnly businessDate, string reason, CancellationToken cancellationToken);
    Task<CapitalReversalRequestDto> ApproveDepositReversalAsync(Guid entryId, CancellationToken cancellationToken);
    Task<IReadOnlyList<CapitalReversalRequestDto>> ListDepositReversalsAsync(string? status, CancellationToken cancellationToken);

    Task<CapitalLedgerEntryDto> CreditLoanRetentionInActiveTxAsync(
        Guid memberId,
        string accountType,
        DateOnly businessDate,
        decimal amount,
        string sourceEventId,
        Guid journalEntryId,
        string? orRef,
        CancellationToken cancellationToken);

    Task<CapitalLedgerEntryDto> PostOpeningBalanceInActiveTxAsync(
        Guid memberId,
        string accountType,
        DateOnly businessDate,
        decimal amount,
        string sourceEventId,
        Guid journalEntryId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<CapitalAccountDto>> GetMemberAccountsAsync(Guid memberId, CancellationToken cancellationToken);
    Task<IReadOnlyList<CapitalLedgerEntryDto>> GetMemberLedgerAsync(Guid memberId, int limit, CancellationToken cancellationToken);
    Task<IReadOnlyList<MemberCapitalBalanceRowDto>> ListAllMemberBalancesAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<WithdrawalRequestDto>> ListWithdrawalRequestsAsync(string? status, CancellationToken cancellationToken);
    Task<decimal> GetMemberBalanceAsync(Guid memberId, string accountType, CancellationToken cancellationToken);
    Task<CapitalDashboardStatsDto> GetDashboardStatsAsync(CancellationToken cancellationToken);
}
