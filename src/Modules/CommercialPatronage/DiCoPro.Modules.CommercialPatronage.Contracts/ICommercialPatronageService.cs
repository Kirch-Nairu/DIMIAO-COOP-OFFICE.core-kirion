namespace DiCoPro.Modules.CommercialPatronage.Contracts;

public sealed record CatalogItemDto(
    Guid Id,
    string ItemCode,
    string ItemName,
    string ItemCategory,
    string UnitOfMeasure,
    decimal DefaultUnitPrice,
    string RevenueSystemRole,
    bool IsActive,
    bool AllowPriceOverride = false);

public sealed record PatronageInvoiceDto(
    Guid Id,
    string InvoiceNo,
    Guid? MemberId,
    string BuyerName,
    Guid ItemId,
    string ItemName,
    DateOnly BusinessDate,
    decimal Quantity,
    decimal UnitPrice,
    decimal TotalAmount,
    decimal AmountPaid,
    decimal BalanceDue,
    string PaymentStatus,
    string? OrSiRef,
    Guid? JournalEntryId,
    DateTimeOffset RecordedAtUtc,
    string? Description = null,
    string? Remarks = null);

public sealed record ArSettlementDto(
    Guid Id,
    string ReferenceNo,
    Guid InvoiceId,
    Guid CashBankAccountId,
    DateOnly BusinessDate,
    decimal Amount,
    string? OrRef,
    Guid? JournalEntryId,
    DateTimeOffset RecordedAtUtc);

public sealed record MemberPatronageSummaryDto(
    Guid MemberId,
    decimal CommercialPurchasesTotal,
    decimal OpenTradeArBalance,
    decimal LoanInterestPaidIncluded,
    bool IncludeLoanInterestToggleActive,
    decimal TotalPatronageBase,
    int FiscalYear = 0);

public sealed record MemberAnnualPatronageRowDto(
    Guid MemberId,
    string MemberCode,
    string FullName,
    int FiscalYear,
    decimal CommercialPurchasesTotal,
    decimal OpenTradeArBalance,
    decimal LoanInterestPaidIncluded,
    decimal TotalPatronageBase);

public sealed record InvoiceVoidRequestDto(
    Guid Id,
    Guid InvoiceId,
    DateOnly BusinessDate,
    string Reason,
    string Status,
    Guid PreparedByUserId,
    Guid? ApprovedByUserId,
    Guid? ReversalJournalEntryId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? DecidedAtUtc);

public sealed record CommercialDashboardStatsDto(
    int OpenArInvoiceCount,
    decimal OpenArTotal);

/// <summary>
/// Acyclic read-only lookup for CapitalDeposits to inspect open Trade AR without introducing a DI cycle.
/// </summary>
public interface IMemberTradeArLookup
{
    Task<decimal> GetMemberOpenTradeArAsync(Guid memberId, CancellationToken cancellationToken);
}

public interface ICommercialPatronageService
{
    Task<IReadOnlyList<CatalogItemDto>> SeedDefaultCatalogAsync(CancellationToken cancellationToken);
    Task<CatalogItemDto> CreateCatalogItemAsync(string itemCode, string itemName, string category, string uom, decimal unitPrice, CancellationToken cancellationToken, bool? allowPriceOverride = null);
    Task<CatalogItemDto> UpdateCatalogItemAsync(Guid itemId, string itemName, string uom, decimal unitPrice, bool isActive, bool allowPriceOverride, CancellationToken cancellationToken);
    Task<IReadOnlyList<CatalogItemDto>> ListCatalogItemsAsync(CancellationToken cancellationToken);

    Task<PatronageInvoiceDto> CreateSaleInvoiceAsync(
        Guid? memberId,
        string? buyerName,
        Guid itemId,
        DateOnly businessDate,
        decimal quantity,
        decimal? unitPriceOverride,
        decimal amountPaid,
        Guid? cashBankAccountId,
        string? orSiRef,
        CancellationToken cancellationToken,
        string? description = null,
        string? remarks = null);

    Task<ArSettlementDto> SettleInvoiceArAsync(
        Guid invoiceId,
        Guid cashBankAccountId,
        DateOnly businessDate,
        decimal amount,
        string? orRef,
        CancellationToken cancellationToken);

    Task<InvoiceVoidRequestDto> RequestInvoiceVoidAsync(Guid invoiceId, DateOnly businessDate, string reason, CancellationToken cancellationToken);
    Task<InvoiceVoidRequestDto> ApproveInvoiceVoidAsync(Guid invoiceId, CancellationToken cancellationToken);
    Task<IReadOnlyList<InvoiceVoidRequestDto>> ListInvoiceVoidsAsync(string? status, CancellationToken cancellationToken);
    Task<(PatronageInvoiceDto UpdatedInvoice, decimal OffsetApplied)> ApplyCapitalDebtOffsetToInvoiceInActiveTxAsync(Guid invoiceId, decimal offsetAmount, CancellationToken cancellationToken);
    Task<PatronageInvoiceDto> PostOpeningTradeArInActiveTxAsync(
        Guid memberId,
        decimal openingTradeArBalance,
        DateOnly cutOffDate,
        Guid journalEntryId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<PatronageInvoiceDto>> ListInvoicesAsync(Guid? memberId, string? paymentStatus, CancellationToken cancellationToken);
    Task<(IReadOnlyList<PatronageInvoiceDto> Items, int TotalCount)> ListInvoicesPagedAsync(Guid? memberId, string? paymentStatus, string? search, int page, int pageSize, CancellationToken cancellationToken);
    Task<MemberPatronageSummaryDto> GetMemberPatronageSummaryAsync(Guid memberId, CancellationToken cancellationToken, int? fiscalYear = null);
    Task<IReadOnlyList<MemberAnnualPatronageRowDto>> ListAllMembersPatronageSummaryAsync(int fiscalYear, CancellationToken cancellationToken);
    Task<decimal> GetMemberOpenTradeArAsync(Guid memberId, CancellationToken cancellationToken);
    Task<CommercialDashboardStatsDto> GetDashboardStatsAsync(CancellationToken cancellationToken);
}
