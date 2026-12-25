namespace DiCoPro.Modules.CommercialPatronage.Contracts;

public sealed record CatalogItemDto(
    Guid Id,
    string ItemCode,
    string ItemName,
    string ItemCategory,
    string UnitOfMeasure,
    decimal DefaultUnitPrice,
    string RevenueSystemRole,
    bool IsActive);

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
    DateTimeOffset RecordedAtUtc);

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
    decimal TotalPatronageBase);

public sealed record CommercialDashboardStatsDto(
    int OpenArInvoiceCount,
    decimal OpenArTotal);

public interface ICommercialPatronageService
{
    Task<IReadOnlyList<CatalogItemDto>> SeedDefaultCatalogAsync(CancellationToken cancellationToken);
    Task<CatalogItemDto> CreateCatalogItemAsync(string itemCode, string itemName, string category, string uom, decimal unitPrice, CancellationToken cancellationToken);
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
        CancellationToken cancellationToken);

    Task<ArSettlementDto> SettleInvoiceArAsync(
        Guid invoiceId,
        Guid cashBankAccountId,
        DateOnly businessDate,
        decimal amount,
        string? orRef,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<PatronageInvoiceDto>> ListInvoicesAsync(Guid? memberId, string? paymentStatus, CancellationToken cancellationToken);
    Task<(IReadOnlyList<PatronageInvoiceDto> Items, int TotalCount)> ListInvoicesPagedAsync(Guid? memberId, string? paymentStatus, string? search, int page, int pageSize, CancellationToken cancellationToken);
    Task<MemberPatronageSummaryDto> GetMemberPatronageSummaryAsync(Guid memberId, CancellationToken cancellationToken);
    Task<decimal> GetMemberOpenTradeArAsync(Guid memberId, CancellationToken cancellationToken);
    Task<CommercialDashboardStatsDto> GetDashboardStatsAsync(CancellationToken cancellationToken);
}
