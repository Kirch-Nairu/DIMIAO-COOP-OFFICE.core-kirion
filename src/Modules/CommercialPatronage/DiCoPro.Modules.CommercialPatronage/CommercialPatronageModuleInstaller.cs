using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.CommercialPatronage.Contracts;
using DiCoPro.Modules.CommercialPatronage.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DiCoPro.Modules.CommercialPatronage;

public sealed class CommercialPatronageModuleInstaller : IModuleInstaller
{
    public string ModuleName => "CommercialPatronage";
    public string SchemaName => "commercial";
    public int MigrationOrder => 100;

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<CommercialPatronageService>();
        services.AddScoped<ICommercialPatronageService>(sp => sp.GetRequiredService<CommercialPatronageService>());
        services.AddScoped<ISubledgerParityProvider>(sp => sp.GetRequiredService<CommercialPatronageService>());
        services.AddScoped<IMemberTradeArLookup, MemberTradeArLookup>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/commercial");

        group.MapGet("/catalog", async (CommercialPatronageService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListCatalogItemsAsync(ct)));

        group.MapPost("/catalog/seed-defaults", async (CommercialPatronageService svc, CancellationToken ct) =>
            Results.Created("/api/v1/commercial/catalog", await svc.SeedDefaultCatalogAsync(ct)));

        group.MapPost("/catalog", async (CreateCatalogItemRequest req, CommercialPatronageService svc, CancellationToken ct) =>
            Results.Created("/api/v1/commercial/catalog", await svc.CreateCatalogItemAsync(
                req.ItemCode, req.ItemName, req.ItemCategory, req.UnitOfMeasure, req.DefaultUnitPrice, ct, req.AllowPriceOverride)));

        group.MapPut("/catalog/{id:guid}", async (Guid id, UpdateCatalogItemRequest req, CommercialPatronageService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdateCatalogItemAsync(
                id, req.ItemName, req.UnitOfMeasure, req.DefaultUnitPrice, req.IsActive, req.AllowPriceOverride, ct)));

        group.MapGet("/invoices", async (HttpContext http, Guid? memberId, string? paymentStatus, string? search, int? page, int? pageSize, CommercialPatronageService svc, CancellationToken ct) =>
        {
            var resolvedPage = Math.Max(1, page ?? 1);
            var resolvedSize = Math.Clamp(pageSize ?? 200, 1, 1000);
            var (items, totalCount) = await svc.ListInvoicesPagedAsync(memberId, paymentStatus, search, resolvedPage, resolvedSize, ct);
            http.Response.Headers["X-Total-Count"] = totalCount.ToString();
            http.Response.Headers["X-Page"] = resolvedPage.ToString();
            http.Response.Headers["X-Page-Size"] = resolvedSize.ToString();
            return Results.Ok(items);
        });

        group.MapPost("/invoices", async (CreateSaleInvoiceRequest req, CommercialPatronageService svc, IBusinessClock clock, CancellationToken ct) =>
        {
            var inv = await svc.CreateSaleInvoiceAsync(
                req.MemberId, req.BuyerName, req.ItemId, req.BusinessDate ?? clock.BusinessDate,
                req.Quantity, req.UnitPriceOverride, req.AmountPaid, req.CashBankAccountId, req.OrSiRef, ct,
                req.Description, req.Remarks);
            return Results.Created($"/api/v1/commercial/invoices/{inv.Id}", inv);
        });

        group.MapPost("/invoices/{id:guid}/settle", async (Guid id, SettleArRequest req, CommercialPatronageService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Created($"/api/v1/commercial/invoices/{id}/settle", await svc.SettleInvoiceArAsync(
                id, req.CashBankAccountId, req.BusinessDate ?? clock.BusinessDate, req.Amount, req.OrRef, ct)));

        group.MapGet("/voids", async (string? status, CommercialPatronageService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListInvoiceVoidsAsync(status, ct)));

        group.MapPost("/invoices/{id:guid}/void-request", async (Guid id, VoidInvoiceRequest req, CommercialPatronageService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Created($"/api/v1/commercial/invoices/{id}/void-request", await svc.RequestInvoiceVoidAsync(
                id, req.BusinessDate ?? clock.BusinessDate, req.Reason, ct)));

        group.MapPost("/invoices/{id:guid}/approve", async (Guid id, CommercialPatronageService svc, CancellationToken ct) =>
            Results.Ok(await svc.ApproveInvoiceVoidAsync(id, ct)));

        group.MapGet("/members/{memberId:guid}/patronage", async (Guid memberId, int? fiscalYear, CommercialPatronageService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetMemberPatronageSummaryAsync(memberId, ct, fiscalYear)));

        group.MapGet("/patronage/summary", async (int? fiscalYear, CommercialPatronageService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Ok(await svc.ListAllMembersPatronageSummaryAsync(fiscalYear ?? clock.BusinessDate.Year, ct)));
    }

    public async Task EnsureSchemaAsync(NpgsqlConnection migrationConnection, string appRoleName, CancellationToken cancellationToken)
    {
        var sql = $"""
            CREATE SCHEMA IF NOT EXISTS commercial;
            CREATE SEQUENCE IF NOT EXISTS commercial.invoice_no_seq START 1;
            CREATE SEQUENCE IF NOT EXISTS commercial.ar_settle_seq START 1;

            CREATE TABLE IF NOT EXISTS commercial.catalog_items (
                id UUID PRIMARY KEY,
                item_code TEXT NOT NULL UNIQUE,
                item_name TEXT NOT NULL,
                item_category TEXT NOT NULL CHECK (item_category IN ('PRODUCT', 'SERVICE')),
                unit_of_measure TEXT NOT NULL,
                default_unit_price NUMERIC(14,2) NOT NULL CHECK (default_unit_price >= 0),
                revenue_system_role TEXT NOT NULL,
                is_active BOOLEAN NOT NULL DEFAULT TRUE,
                allow_price_override BOOLEAN NOT NULL DEFAULT FALSE
            );

            DO $$
            BEGIN
                IF NOT EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'commercial' AND table_name = 'catalog_items' AND column_name = 'allow_price_override'
                ) THEN
                    ALTER TABLE commercial.catalog_items ADD COLUMN allow_price_override BOOLEAN NOT NULL DEFAULT FALSE;
                    UPDATE commercial.catalog_items SET allow_price_override = TRUE WHERE item_category = 'SERVICE';
                END IF;
            END $$;

            CREATE TABLE IF NOT EXISTS commercial.patronage_invoices (
                id UUID PRIMARY KEY,
                invoice_no TEXT NOT NULL UNIQUE,
                member_id UUID NULL,
                buyer_name TEXT NOT NULL,
                item_id UUID NOT NULL REFERENCES commercial.catalog_items(id),
                item_name TEXT NOT NULL,
                business_date DATE NOT NULL,
                quantity NUMERIC(12,2) NOT NULL CHECK (quantity > 0),
                unit_price NUMERIC(14,2) NOT NULL CHECK (unit_price >= 0),
                total_amount NUMERIC(14,2) NOT NULL CHECK (total_amount > 0),
                amount_paid NUMERIC(14,2) NOT NULL DEFAULT 0 CHECK (amount_paid >= 0 AND amount_paid <= total_amount),
                balance_due NUMERIC(14,2) NOT NULL CHECK (balance_due = total_amount - amount_paid AND balance_due >= 0),
                payment_status TEXT NOT NULL CHECK (payment_status IN ('UNPAID', 'PARTIALLY_PAID', 'PAID', 'VOIDED')),
                or_si_ref TEXT NULL,
                description TEXT NULL,
                remarks TEXT NULL,
                journal_entry_id UUID NULL,
                recorded_by_user_id UUID NOT NULL,
                recorded_at_utc TIMESTAMPTZ NOT NULL
            );

            ALTER TABLE commercial.patronage_invoices ADD COLUMN IF NOT EXISTS description TEXT NULL;
            ALTER TABLE commercial.patronage_invoices ADD COLUMN IF NOT EXISTS remarks TEXT NULL;

            CREATE TABLE IF NOT EXISTS commercial.patronage_ar_settlements (
                id UUID PRIMARY KEY,
                reference_no TEXT NOT NULL UNIQUE,
                invoice_id UUID NOT NULL REFERENCES commercial.patronage_invoices(id),
                cash_bank_account_id UUID NOT NULL,
                business_date DATE NOT NULL,
                amount NUMERIC(14,2) NOT NULL CHECK (amount > 0),
                or_ref TEXT NULL,
                journal_entry_id UUID NULL,
                recorded_by_user_id UUID NOT NULL,
                recorded_at_utc TIMESTAMPTZ NOT NULL
            );

            CREATE TABLE IF NOT EXISTS commercial.invoice_void_requests (
                id UUID PRIMARY KEY,
                invoice_id UUID NOT NULL REFERENCES commercial.patronage_invoices(id),
                business_date DATE NOT NULL,
                reason TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('PENDING_APPROVAL', 'APPROVED', 'REJECTED')),
                prepared_by_user_id UUID NOT NULL,
                approved_by_user_id UUID NULL,
                reversal_journal_entry_id UUID NULL,
                created_at_utc TIMESTAMPTZ NOT NULL,
                decided_at_utc TIMESTAMPTZ NULL
            );

            CREATE UNIQUE INDEX IF NOT EXISTS ux_commercial_void_active
                ON commercial.invoice_void_requests (invoice_id)
                WHERE status IN ('PENDING_APPROVAL', 'APPROVED');

            GRANT USAGE ON SCHEMA commercial TO "{appRoleName}";
            GRANT USAGE, SELECT ON SEQUENCE commercial.invoice_no_seq, commercial.ar_settle_seq TO "{appRoleName}";
            GRANT SELECT, INSERT, UPDATE ON commercial.catalog_items, commercial.patronage_invoices, commercial.invoice_void_requests TO "{appRoleName}";
            GRANT SELECT, INSERT ON commercial.patronage_ar_settlements TO "{appRoleName}";
            REVOKE UPDATE, DELETE, TRUNCATE ON commercial.patronage_ar_settlements FROM "{appRoleName}";
            REVOKE DELETE, TRUNCATE ON commercial.catalog_items, commercial.patronage_invoices, commercial.invoice_void_requests FROM "{appRoleName}";
            """;

        await using var cmd = migrationConnection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public sealed record CreateCatalogItemRequest(string ItemCode, string ItemName, string ItemCategory, string UnitOfMeasure, decimal DefaultUnitPrice, bool? AllowPriceOverride = null);
    public sealed record UpdateCatalogItemRequest(string ItemName, string UnitOfMeasure, decimal DefaultUnitPrice, bool IsActive, bool AllowPriceOverride);
    public sealed record CreateSaleInvoiceRequest(Guid? MemberId, string? BuyerName, Guid ItemId, DateOnly? BusinessDate, decimal Quantity, decimal? UnitPriceOverride, decimal AmountPaid, Guid? CashBankAccountId, string? OrSiRef, string? Description = null, string? Remarks = null);
    public sealed record SettleArRequest(Guid CashBankAccountId, DateOnly? BusinessDate, decimal Amount, string? OrRef);
    public sealed record VoidInvoiceRequest(DateOnly? BusinessDate, string Reason);
}
