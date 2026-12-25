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

public sealed record DisbursementRequestDto(
    Guid Id,
    Guid CashBankAccountId,
    DateOnly BusinessDate,
    decimal Amount,
    Guid CounterAccountId,
    string PayeeName,
    string Description,
    string? CvRef,
    string Status,
    Guid PreparedByUserId,
    Guid? ApprovedByUserId,
    string? RejectionReason,
    Guid? CashTransactionId,
    Guid? JournalEntryId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? DecidedAtUtc);

public sealed record DailyCashCountDto(
    Guid Id,
    Guid CashBankAccountId,
    DateOnly BusinessDate,
    decimal SystemBookBalance,
    decimal PhysicalCountedAmount,
    decimal VarianceAmount,
    string DenominationsJson,
    string? Remarks,
    string Status,
    Guid CountedByUserId,
    Guid? VerifiedByUserId,
    DateTimeOffset CountedAtUtc,
    DateTimeOffset? VerifiedAtUtc);

public sealed record BankReconciliationDto(
    Guid Id,
    Guid CashBankAccountId,
    DateOnly StatementDate,
    decimal BankStatementBalance,
    decimal DepositsInTransit,
    decimal OutstandingChecks,
    decimal AdjustedBankBalance,
    decimal GlBookBalance,
    decimal VarianceAmount,
    string? Notes,
    string Status,
    Guid PreparedByUserId,
    Guid? ApprovedByUserId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ApprovedAtUtc);

public interface ITreasuryService
{
    Task<IReadOnlyList<CashBankAccountDto>> SeedDefaultCashBankAccountsAsync(CancellationToken cancellationToken);
    Task<CashBankAccountDto> CreateCashBankAccountAsync(
        string accountCode,
        string accountName,
        string accountKind,
        string? bankName,
        string? maskedAccountNumber,
        Guid glAccountId,
        CancellationToken cancellationToken);
    Task<CashBankAccountDto> UpdateCashBankAccountAsync(
        Guid accountId,
        string accountName,
        string? bankName,
        string? maskedAccountNumber,
        bool isActive,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<CashBankAccountDto>> ListCashBankAccountsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<CashTransactionListItemDto>> ListRecentTransactionsAsync(int limit, CancellationToken cancellationToken);
    Task<CashBankAccountDto> GetAccountByCodeAsync(string accountCode, CancellationToken cancellationToken);
    Task<CashBankAccountDto> GetAccountByIdAsync(Guid accountId, CancellationToken cancellationToken);
    Task<bool> IsGlAccountBoundToTreasuryAsync(Guid glAccountId, CancellationToken cancellationToken);
    Task<CashTransactionDto> GetTransactionByIdAsync(Guid transactionId, CancellationToken cancellationToken);
    Task<CashTransactionDto?> FindTransactionBySourceEventIdAsync(string sourceEventId, CancellationToken cancellationToken);
    Task<CashTransactionDto> RecordMovementInActiveTxAsync(RecordTreasuryMovementCommand command, CancellationToken cancellationToken);
    Task<CashTransactionDto> RecordStandaloneReceiptAsync(
        Guid cashBankAccountId,
        DateOnly businessDate,
        decimal amount,
        string? creditSystemRole,
        string counterpartyName,
        string description,
        string? orRef,
        CancellationToken cancellationToken,
        Guid? counterAccountId = null);
    Task<CashTransactionDto> RecordStandaloneDisbursementAsync(
        Guid cashBankAccountId,
        DateOnly businessDate,
        decimal amount,
        string? debitSystemRole,
        string payeeName,
        string description,
        string? cvRef,
        CancellationToken cancellationToken,
        Guid? counterAccountId = null);
    Task<DisbursementRequestDto> RequestHighValueDisbursementAsync(
        Guid cashBankAccountId,
        DateOnly businessDate,
        decimal amount,
        Guid? counterAccountId,
        string? debitSystemRole,
        string payeeName,
        string description,
        string? cvRef,
        CancellationToken cancellationToken);
    Task<DisbursementRequestDto> ApproveDisbursementRequestAsync(Guid requestId, CancellationToken cancellationToken);
    Task<DisbursementRequestDto> RejectDisbursementRequestAsync(Guid requestId, string reason, CancellationToken cancellationToken);
    Task<IReadOnlyList<DisbursementRequestDto>> ListDisbursementRequestsAsync(string? status, CancellationToken cancellationToken);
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
    Task<DailyCashCountDto> RecordDailyCashCountAsync(
        Guid cashBankAccountId,
        DateOnly businessDate,
        decimal physicalCountedAmount,
        string? denominationsJson,
        string? remarks,
        CancellationToken cancellationToken);
    Task<DailyCashCountDto> VerifyDailyCashCountAsync(Guid cashCountId, CancellationToken cancellationToken);
    Task<IReadOnlyList<DailyCashCountDto>> ListDailyCashCountsAsync(CancellationToken cancellationToken);
    Task<BankReconciliationDto> CreateBankReconciliationAsync(
        Guid cashBankAccountId,
        DateOnly statementDate,
        decimal bankStatementBalance,
        decimal depositsInTransit,
        decimal outstandingChecks,
        string? notes,
        CancellationToken cancellationToken);
    Task<BankReconciliationDto> ApproveBankReconciliationAsync(Guid reconciliationId, CancellationToken cancellationToken);
    Task<IReadOnlyList<BankReconciliationDto>> ListBankReconciliationsAsync(CancellationToken cancellationToken);
    Task<TreasuryDashboardStatsDto> GetDashboardStatsAsync(CancellationToken cancellationToken);
}
