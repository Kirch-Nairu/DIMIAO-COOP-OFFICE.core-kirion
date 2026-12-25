namespace DiCoPro.Modules.Documents.Contracts;

public static class PhysicalSerialTypes
{
    public const string BirOr = "BIR_OR";
    public const string BirSi = "BIR_SI";
    public const string CashVoucher = "CV";
    public const string PromissoryNote = "PN";
}

public sealed record PhysicalSerialDto(
    Guid Id,
    string SerialType,
    string SerialNo,
    string SourceModule,
    string SourceEntityId,
    DateTimeOffset RegisteredAtUtc,
    string Status = "ACTIVE",
    DateTimeOffset? VoidedAtUtc = null,
    string? VoidedReason = null);

public sealed record RenderedPdfDocument(
    string DocumentNo,
    string FileName,
    string Sha256Hash,
    byte[] PdfBytes);

/// <summary>
/// DB-bound Payment Slip request. Lookups resolve authoritative payor, date, amount, and BIR OR directly
/// from persisted treasury.cash_transactions (preventing client-forged receipts).
/// </summary>
public sealed record PaymentSlipRequest(
    Guid? CashTransactionId = null,
    string? SourceEventId = null,
    string? Remarks = null);

/// <summary>
/// DB-bound Cash Disbursement Voucher request bound to a persisted DISBURSEMENT row.
/// </summary>
public sealed record CashVoucherRequest(
    Guid? CashTransactionId = null,
    string? SourceEventId = null,
    string? DescriptionOverride = null);

public interface IPhysicalSerialRegistryService
{
    Task<PhysicalSerialDto> RegisterPhysicalSerialInActiveTxAsync(
        string serialType,
        string serialNo,
        string sourceModule,
        string sourceEntityId,
        CancellationToken cancellationToken);

    Task<int> VoidSerialBySourceInActiveTxAsync(
        string sourceModule,
        string sourceEntityId,
        string reason,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<PhysicalSerialDto>> ListSerialsAsync(string? serialType, CancellationToken cancellationToken);
}

public interface IDocumentsService
{
    Task<RenderedPdfDocument> GeneratePaymentSlipPdfAsync(PaymentSlipRequest request, CancellationToken cancellationToken);
    Task<RenderedPdfDocument> GenerateCashVoucherPdfAsync(CashVoucherRequest request, CancellationToken cancellationToken);
    Task<RenderedPdfDocument> GenerateLoanDisclosurePdfAsync(Guid loanId, CancellationToken cancellationToken);
    Task<RenderedPdfDocument> GenerateMemberSoaPdfAsync(Guid memberId, CancellationToken cancellationToken);
    Task<RenderedPdfDocument> GenerateTrialBalancePdfAsync(CancellationToken cancellationToken);
}
