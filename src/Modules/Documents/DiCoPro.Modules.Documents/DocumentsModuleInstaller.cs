using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.Documents.Contracts;
using DiCoPro.Modules.Documents.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DiCoPro.Modules.Documents;

public sealed class DocumentsModuleInstaller : IModuleInstaller
{
    public string ModuleName => "Documents";
    public string SchemaName => "documents";
    public int MigrationOrder => 80;

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<PhysicalSerialRegistryService>();
        services.AddScoped<IPhysicalSerialRegistryService>(sp => sp.GetRequiredService<PhysicalSerialRegistryService>());
        services.AddScoped<DocumentsService>();
        services.AddScoped<IDocumentsService>(sp => sp.GetRequiredService<DocumentsService>());
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/documents");

        group.MapGet("/serials", async (string? serialType, PhysicalSerialRegistryService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListSerialsAsync(serialType, ct)));

        group.MapPost("/payment-slip.pdf", async (PaymentSlipRequest req, DocumentsService svc, CancellationToken ct) =>
        {
            var doc = await svc.GeneratePaymentSlipPdfAsync(req, ct);
            return Results.File(doc.PdfBytes, "application/pdf", doc.FileName);
        });

        group.MapPost("/cash-voucher.pdf", async (CashVoucherRequest req, DocumentsService svc, CancellationToken ct) =>
        {
            var doc = await svc.GenerateCashVoucherPdfAsync(req, ct);
            return Results.File(doc.PdfBytes, "application/pdf", doc.FileName);
        });

        group.MapGet("/loans/{loanId:guid}/disclosure.pdf", async (Guid loanId, DocumentsService svc, CancellationToken ct) =>
        {
            var doc = await svc.GenerateLoanDisclosurePdfAsync(loanId, ct);
            return Results.File(doc.PdfBytes, "application/pdf", doc.FileName);
        });

        group.MapGet("/members/{memberId:guid}/soa.pdf", async (Guid memberId, DocumentsService svc, CancellationToken ct) =>
        {
            var doc = await svc.GenerateMemberSoaPdfAsync(memberId, ct);
            return Results.File(doc.PdfBytes, "application/pdf", doc.FileName);
        });

        group.MapGet("/trial-balance.pdf", async (DocumentsService svc, CancellationToken ct) =>
        {
            var doc = await svc.GenerateTrialBalancePdfAsync(ct);
            return Results.File(doc.PdfBytes, "application/pdf", doc.FileName);
        });
    }

    public async Task EnsureSchemaAsync(NpgsqlConnection migrationConnection, string appRoleName, CancellationToken cancellationToken)
    {
        var sql = $"""
            CREATE SCHEMA IF NOT EXISTS documents;
            CREATE SEQUENCE IF NOT EXISTS documents.doc_no_seq START 1;

            CREATE TABLE IF NOT EXISTS documents.serial_registry (
                id UUID PRIMARY KEY,
                serial_type TEXT NOT NULL CHECK (serial_type IN ('BIR_OR', 'BIR_SI', 'CV', 'PN')),
                serial_no TEXT NOT NULL,
                source_module TEXT NOT NULL,
                source_entity_id TEXT NOT NULL,
                registered_by_user_id UUID NOT NULL,
                registered_at_utc TIMESTAMPTZ NOT NULL,
                UNIQUE (serial_type, serial_no)
            );

            CREATE TABLE IF NOT EXISTS documents.issued_documents (
                id UUID PRIMARY KEY,
                document_no TEXT NOT NULL UNIQUE,
                document_type TEXT NOT NULL,
                member_id UUID NULL,
                reference_entity_id TEXT NOT NULL,
                physical_serial_ref TEXT NULL,
                sha256_hash TEXT NOT NULL,
                issued_by_user_id UUID NOT NULL,
                issued_at_utc TIMESTAMPTZ NOT NULL
            );

            GRANT USAGE ON SCHEMA documents TO "{appRoleName}";
            GRANT USAGE, SELECT ON SEQUENCE documents.doc_no_seq TO "{appRoleName}";
            GRANT SELECT, INSERT ON documents.serial_registry, documents.issued_documents TO "{appRoleName}";
            REVOKE UPDATE, DELETE, TRUNCATE ON documents.serial_registry, documents.issued_documents FROM "{appRoleName}";
            """;

        await using var cmd = migrationConnection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}
