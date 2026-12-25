namespace DiCoPro.Modules.Treasury.Contracts;

public sealed record CashBankAccountDto(
    Guid Id,
    string AccountCode,
    string AccountName,
    string AccountKind,
    string? BankName,
    string? MaskedAccountNumber,
    Guid GlAccountId,
    string GlSystemRole,
    decimal OpeningBalance,
    decimal CurrentBalance,
    bool IsActive);

public sealed record CashTransactionDto(
    Guid Id,
    string ReferenceNo,
    DateOnly BusinessDate,
    string Direction,
    Guid CashBankAccountId,
    decimal Amount,
    string CounterpartyName,
    Guid? MemberId,
    string SourceModule,
    string SourceEventId,
    string? OrCvRef,
    Guid? JournalEntryId,
    DateTimeOffset RecordedAtUtc);

public sealed record CashTransactionListItemDto(
    Guid Id,
    string ReferenceNo,
    DateOnly BusinessDate,
    string Direction,
    Guid CashBankAccountId,
    string AccountCode,
    string AccountName,
    decimal Amount,
    string CounterpartyName,
    Guid? MemberId,
    string SourceModule,
    string? OrCvRef,
    DateTimeOffset RecordedAtUtc);

public sealed record RecordTreasuryMovementCommand(
    Guid CashBankAccountId,
    DateOnly BusinessDate,
    string Direction, // RECEIPT | DISBURSEMENT | OPENING
    decimal Amount,
    string CounterpartyName,
    string SourceModule,
    string SourceEventId,
    Guid? MemberId = null,
    string? OrCvRef = null,
    Guid? JournalEntryId = null,
    bool AllowNegativeBalance = false);

public sealed record TreasuryReversalRequestDto(
    Guid Id,
    Guid TransactionId,
    DateOnly BusinessDate,
    string Reason,
    string Status,
    Guid PreparedByUserId,
    Guid? ApprovedByUserId,
    Guid? ReversalJournalEntryId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? DecidedAtUtc);

public sealed record TreasuryDashboardStatsDto(
    decimal CashTotal,
    decimal BankTotal,
    decimal CombinedTotal);

public interface ITreasuryService
{
    Task<IReadOnlyList<CashBankAccountDto>> SeedDefaultCashBankAccountsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<CashBankAccountDto>> ListCashBankAccountsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<CashTransactionListItemDto>> ListRecentTransactionsAsync(int limit, CancellationToken cancellationToken);
    Task<CashBankAccountDto> GetAccountByCodeAsync(string accountCode, CancellationToken cancellationToken);
    Task<CashBankAccountDto> GetAccountByIdAsync(Guid accountId, CancellationToken cancellationToken);
    Task<CashTransactionDto> GetTransactionByIdAsync(Guid transactionId, CancellationToken cancellationToken);
    Task<CashTransactionDto?> FindTransactionBySourceEventIdAsync(string sourceEventId, CancellationToken cancellationToken);
    Task<CashTransactionDto> RecordMovementInActiveTxAsync(RecordTreasuryMovementCommand command, CancellationToken cancellationToken);
    Task<CashTransactionDto> RecordStandaloneReceiptAsync(
        Guid cashBankAccountId,
        DateOnly businessDate,
        decimal amount,
        string creditSystemRole,
        string counterpartyName,
        string description,
        string? orRef,
        CancellationToken cancellationToken);
    Task<CashTransactionDto> RecordStandaloneDisbursementAsync(
        Guid cashBankAccountId,
        DateOnly businessDate,
        decimal amount,
        string debitSystemRole,
        string payeeName,
        string description,
        string? cvRef,
        CancellationToken cancellationToken);
    Task<(CashTransactionDto OutTx, CashTransactionDto InTx, Guid JournalEntryId)> RecordInterAccountTransferAsync(
        Guid fromAccountId,
        Guid toAccountId,
        DateOnly businessDate,
        decimal amount,
        string? slipRef,
        string remarks,
        CancellationToken cancellationToken);
    Task<TreasuryReversalRequestDto> RequestTransactionReversalAsync(Guid transactionId, DateOnly businessDate, string reason, CancellationToken cancellationToken);
    Task<TreasuryReversalRequestDto> ApproveTransactionReversalAsync(Guid transactionId, CancellationToken cancellationToken);
    Task<IReadOnlyList<TreasuryReversalRequestDto>> ListTransactionReversalsAsync(string? status, CancellationToken cancellationToken);
    Task<TreasuryDashboardStatsDto> GetDashboardStatsAsync(CancellationToken cancellationToken);
}
