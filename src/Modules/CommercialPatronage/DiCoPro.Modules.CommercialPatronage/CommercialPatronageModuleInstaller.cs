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
                req.ItemCode, req.ItemName, req.ItemCategory, req.UnitOfMeasure, req.DefaultUnitPrice, ct)));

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
                req.Quantity, req.UnitPriceOverride, req.AmountPaid, req.CashBankAccountId, req.OrSiRef, ct);
            return Results.Created($"/api/v1/commercial/invoices/{inv.Id}", inv);
        });

        group.MapPost("/invoices/{id:guid}/settle", async (Guid id, SettleArRequest req, CommercialPatronageService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Created($"/api/v1/commercial/invoices/{id}/settle", await svc.SettleInvoiceArAsync(
                id, req.CashBankAccountId, req.BusinessDate ?? clock.BusinessDate, req.Amount, req.OrRef, ct)));

        group.MapGet("/members/{memberId:guid}/patronage", async (Guid memberId, CommercialPatronageService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetMemberPatronageSummaryAsync(memberId, ct)));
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
                is_active BOOLEAN NOT NULL DEFAULT TRUE
            );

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
                journal_entry_id UUID NULL,
                recorded_by_user_id UUID NOT NULL,
                recorded_at_utc TIMESTAMPTZ NOT NULL
            );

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

            GRANT USAGE ON SCHEMA commercial TO "{appRoleName}";
            GRANT USAGE, SELECT ON SEQUENCE commercial.invoice_no_seq, commercial.ar_settle_seq TO "{appRoleName}";
            GRANT SELECT, INSERT, UPDATE ON commercial.catalog_items, commercial.patronage_invoices TO "{appRoleName}";
            GRANT SELECT, INSERT ON commercial.patronage_ar_settlements TO "{appRoleName}";
            REVOKE UPDATE, DELETE, TRUNCATE ON commercial.patronage_ar_settlements FROM "{appRoleName}";
            REVOKE DELETE, TRUNCATE ON commercial.catalog_items, commercial.patronage_invoices FROM "{appRoleName}";
            """;

        await using var cmd = migrationConnection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public sealed record CreateCatalogItemRequest(string ItemCode, string ItemName, string ItemCategory, string UnitOfMeasure, decimal DefaultUnitPrice);
    public sealed record CreateSaleInvoiceRequest(Guid? MemberId, string? BuyerName, Guid ItemId, DateOnly? BusinessDate, decimal Quantity, decimal? UnitPriceOverride, decimal AmountPaid, Guid? CashBankAccountId, string? OrSiRef);
    public sealed record SettleArRequest(Guid CashBankAccountId, DateOnly? BusinessDate, decimal Amount, string? OrRef);
}
