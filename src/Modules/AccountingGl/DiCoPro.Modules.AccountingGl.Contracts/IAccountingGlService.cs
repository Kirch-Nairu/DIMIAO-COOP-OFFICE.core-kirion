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
    public const string OfficeAdminExpense = "OFFICE_ADMIN_EXPENSE";
    public const string BadDebtExpense = "BAD_DEBT_EXPENSE";
    public const string AllowanceForProbableLosses = "ALLOWANCE_PROBABLE_LOSSES";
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
    Task<IReadOnlyList<ChartAccountDto>> ListChartOfAccountsAsync(CancellationToken cancellationToken);
    Task<ChartAccountDto> ResolveAccountByRoleAsync(string systemRole, CancellationToken cancellationToken);
    Task<ChartAccountDto> GetAccountByIdAsync(Guid accountId, CancellationToken cancellationToken);
    Task<JournalEntryDto> PostOperationalEntryInActiveTxAsync(PostJournalCommand command, CancellationToken cancellationToken);
    Task<JournalEntryDto> ReverseJournalEntryInActiveTxAsync(Guid originalJournalEntryId, DateOnly businessDate, string reason, CancellationToken cancellationToken);
    Task<decimal> GetPostedAccountNetBalanceByRoleAsync(string systemRole, CancellationToken cancellationToken);
    Task<TrialBalanceReportDto> GetTrialBalanceAsync(CancellationToken cancellationToken);
}
