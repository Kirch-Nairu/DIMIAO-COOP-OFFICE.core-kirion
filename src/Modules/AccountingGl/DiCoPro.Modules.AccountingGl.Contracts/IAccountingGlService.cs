namespace DiCoPro.Modules.AccountingGl.Contracts;

public static class SystemAccountRoles
{
    public const string CashOnHand = "CASH_ON_HAND";
    public const string PettyCash = "PETTY_CASH";
    public const string BankGeneral = "BANK_GENERAL";
    public const string BankSavings = "BANK_SAVINGS";
    public const string LoansReceivable = "LOANS_RECEIVABLE";
    public const string TradeAccountsReceivable = "TRADE_AR";
    public const string AccountsPayable = "ACCOUNTS_PAYABLE";
    public const string MembersSavingsDeposits = "MEMBERS_SAVINGS";
    public const string MembersShareCapital = "MEMBERS_SHARE_CAPITAL";
    public const string ReservesUndividedSurplus = "RESERVES_SURPLUS";
    public const string ProductSales = "PRODUCT_SALES";
    public const string ServiceIncome = "SERVICE_INCOME";
    public const string InterestIncomeLoans = "INTEREST_INCOME_LOANS";
    public const string LoanServiceFeeIncome = "LOAN_SERVICE_FEE_INCOME";
    public const string PenaltyIncome = "PENALTY_INCOME";
    public const string OtherOperatingIncome = "OTHER_OPERATING_INCOME";
    public const string MembershipFeesIncome = "MEMBERSHIP_FEES_INCOME";
    public const string OfficeAdminExpense = "OFFICE_ADMIN_EXPENSE";
    public const string BadDebtExpense = "BAD_DEBT_EXPENSE";
    public const string AllowanceForProbableLosses = "ALLOWANCE_PROBABLE_LOSSES";
    public const string PatronageRefundIscPayable = "PATRONAGE_REFUND_ISC_PAYABLE";
    public const string ReserveFund = "RESERVE_FUND";
    public const string CetfFund = "CETF_FUND";
    public const string OptionalFund = "OPTIONAL_FUND";
    public const string CommunityDevelopmentFund = "COMMUNITY_DEVELOPMENT_FUND";
    public const string FixedAssets = "FIXED_ASSETS";
    public const string AccumulatedDepreciation = "ACCUMULATED_DEPRECIATION";
    public const string OpeningBalanceEquity = "OPENING_BALANCE_EQUITY";
}

public static class CoaPresets
{
    public const string CdaMc202224 = "CDA_MC_2022_24";
    public const string Legacy4DigitExtended = "LEGACY_4_DIGIT_EXTENDED";
}

public sealed record ChartAccountDto(
    Guid Id,
    string AccountCode,
    string? LegacyAccountCode,
    string AccountTitle,
    string AccountType,
    string NormalBalance,
    string? SystemRole,
    bool IsActive);

public sealed record JournalLineInput(
    Guid? AccountId,
    string? SystemRole,
    decimal Debit,
    decimal Credit,
    Guid? MemberId = null,
    Guid? LoanId = null,
    string? Memo = null);

public sealed record PostJournalCommand(
    DateOnly BusinessDate,
    string Description,
    string SourceModule,
    string SourceEventType,
    string SourceEventId,
    IReadOnlyList<JournalLineInput> Lines,
    bool ForcePosted = false,
    bool AllowDraftStagingByPolicy = true);

public sealed record JournalEntryDto(
    Guid Id,
    string VoucherNo,
    DateOnly BusinessDate,
    string Description,
    string SourceModule,
    string SourceEventType,
    string SourceEventId,
    string Status,
    Guid? ReversesJournalEntryId,
    decimal TotalDebits,
    decimal TotalCredits,
    DateTimeOffset RecordedAtUtc,
    DateTimeOffset? PostedAtUtc);

public sealed record JournalLineDetailDto(
    Guid Id,
    int LineNo,
    Guid AccountId,
    string AccountCode,
    string AccountTitle,
    string AccountType,
    decimal Debit,
    decimal Credit,
    Guid? MemberId,
    Guid? LoanId,
    string? Memo);

public sealed record JournalEntryDetailDto(
    JournalEntryDto Header,
    IReadOnlyList<JournalLineDetailDto> Lines);

public sealed record FiscalPeriodDto(
    Guid Id,
    int PeriodYear,
    int PeriodMonth,
    string Status,
    string? Notes,
    Guid PreparedByUserId,
    Guid? ApprovedByUserId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ClosedAtUtc);

public sealed record StatementLineDto(
    Guid AccountId,
    string AccountCode,
    string? LegacyAccountCode,
    string AccountTitle,
    string AccountType,
    string NormalBalance,
    decimal Amount);

public sealed record FinancialConditionStatementDto(
    DateOnly AsOfDate,
    IReadOnlyList<StatementLineDto> Assets,
    IReadOnlyList<StatementLineDto> Liabilities,
    IReadOnlyList<StatementLineDto> Equity,
    decimal TotalAssets,
    decimal TotalLiabilities,
    decimal TotalEquity,
    decimal CurrentNetSurplus,
    decimal TotalLiabilitiesAndEquity,
    decimal BalanceVariance,
    bool IsBalanced);

public sealed record OperationsStatementDto(
    DateOnly FromDate,
    DateOnly ToDate,
    IReadOnlyList<StatementLineDto> IncomeRows,
    IReadOnlyList<StatementLineDto> ExpenseRows,
    decimal TotalIncome,
    decimal TotalExpenses,
    decimal NetSurplus);

public sealed record AccountLedgerLineDto(
    Guid JournalEntryId,
    string VoucherNo,
    DateOnly BusinessDate,
    string Description,
    string SourceModule,
    decimal Debit,
    decimal Credit,
    decimal RunningBalance,
    string? Memo);

public sealed record AccountLedgerCardDto(
    ChartAccountDto Account,
    DateOnly? FromDate,
    DateOnly? ToDate,
    decimal OpeningBalance,
    decimal TotalDebits,
    decimal TotalCredits,
    decimal ClosingBalance,
    IReadOnlyList<AccountLedgerLineDto> Lines);

public sealed record TrialBalanceRowDto(
    Guid AccountId,
    string AccountCode,
    string? LegacyAccountCode,
    string AccountTitle,
    string AccountType,
    string? SystemRole,
    decimal TotalDebits,
    decimal TotalCredits,
    decimal NetDebitLessCredit);

public sealed record TrialBalanceReportDto(
    DateOnly AsOfBusinessDate,
    decimal TotalDebits,
    decimal TotalCredits,
    decimal TrialBalanceDifference,
    bool IsBalanced,
    int DraftJournalCount,
    IReadOnlyList<TrialBalanceRowDto> Rows);

public sealed record SubledgerParityCheckDto(
    string CheckName,
    string SystemAccountRole,
    decimal SubledgerBalance,
    decimal GlBalance,
    decimal Variance,
    bool IsReconciled);

public sealed record FullParityReportDto(
    bool TrialBalanceBalanced,
    decimal TrialBalanceDifference,
    bool AllSubledgersReconciled,
    IReadOnlyList<SubledgerParityCheckDto> Checks);

public interface ISubledgerParityProvider
{
    Task<IReadOnlyList<SubledgerParityCheckDto>> ComputeChecksAsync(
        Func<string, Task<decimal>> getGlBalanceByRoleAsync,
        CancellationToken cancellationToken);
}

public interface ISubledgerParityReportService
{
    Task<FullParityReportDto> GetFullParityReportAsync(CancellationToken cancellationToken);
}

public interface IAccountingGlService
{
    Task<IReadOnlyList<ChartAccountDto>> LoadCoaPresetAsync(string presetName, CancellationToken cancellationToken);
    Task<ChartAccountDto> CreateChartAccountAsync(
        string accountCode,
        string? legacyAccountCode,
        string accountTitle,
        string accountType,
        string normalBalance,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<ChartAccountDto>> ListChartOfAccountsAsync(CancellationToken cancellationToken);
    Task<ChartAccountDto> ResolveAccountByRoleAsync(string systemRole, CancellationToken cancellationToken);
    Task<ChartAccountDto> GetAccountByIdAsync(Guid accountId, CancellationToken cancellationToken);
    Task<JournalEntryDetailDto> GetJournalDetailAsync(Guid journalId, CancellationToken cancellationToken);
    Task<JournalEntryDto> PostOperationalEntryInActiveTxAsync(PostJournalCommand command, CancellationToken cancellationToken);
    Task<JournalEntryDto> ReverseJournalEntryInActiveTxAsync(Guid originalJournalEntryId, DateOnly businessDate, string reason, CancellationToken cancellationToken);
    Task<decimal> GetPostedAccountNetBalanceByRoleAsync(string systemRole, CancellationToken cancellationToken);
    Task<decimal> GetPostedAccountNetBalanceByIdAsync(Guid accountId, CancellationToken cancellationToken, DateOnly? asOfDate = null);
    Task<TrialBalanceReportDto> GetTrialBalanceAsync(CancellationToken cancellationToken);
    Task<TrialBalanceReportDto> GetTrialBalanceAsync(DateOnly? asOfDate, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken);
    Task<FinancialConditionStatementDto> GetFinancialConditionAsync(DateOnly asOfDate, CancellationToken cancellationToken);
    Task<OperationsStatementDto> GetStatementOfOperationsAsync(DateOnly fromDate, DateOnly toDate, CancellationToken cancellationToken);
    Task<AccountLedgerCardDto> GetAccountLedgerAsync(Guid accountId, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken);
    Task<IReadOnlyList<FiscalPeriodDto>> ListFiscalPeriodsAsync(CancellationToken cancellationToken);
    Task<FiscalPeriodDto> RequestClosePeriodAsync(int periodYear, int periodMonth, string? notes, CancellationToken cancellationToken);
    Task<FiscalPeriodDto> ApproveClosePeriodAsync(Guid periodId, CancellationToken cancellationToken);
}
