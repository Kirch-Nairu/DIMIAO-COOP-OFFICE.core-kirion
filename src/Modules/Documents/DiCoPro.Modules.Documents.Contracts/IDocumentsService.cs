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
    DateTimeOffset RegisteredAtUtc);

public sealed record RenderedPdfDocument(
    string DocumentNo,
    string FileName,
    string Sha256Hash,
    byte[] PdfBytes);

public sealed record PaymentSlipRequest(
    Guid? MemberId,
    string PayorName,
    string? MemberCode,
    DateOnly BusinessDate,
    string PaymentCategory,
    decimal Amount,
    string? PhysicalOrRef,
    string? InternalReferenceNo,
    string? Remarks);

public sealed record CashVoucherRequest(
    string PayeeName,
    DateOnly BusinessDate,
    decimal Amount,
    string Description,
    string? PhysicalCvRef,
    string? InternalReferenceNo);

public interface IPhysicalSerialRegistryService
{
    Task<PhysicalSerialDto> RegisterPhysicalSerialInActiveTxAsync(
        string serialType,
        string serialNo,
        string sourceModule,
        string sourceEntityId,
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
