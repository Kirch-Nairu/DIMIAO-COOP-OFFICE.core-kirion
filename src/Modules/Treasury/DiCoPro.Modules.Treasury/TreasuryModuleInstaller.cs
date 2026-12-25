using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.Treasury.Contracts;
using DiCoPro.Modules.Treasury.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DiCoPro.Modules.Treasury;

public sealed class TreasuryModuleInstaller : IModuleInstaller
{
    public string ModuleName => "Treasury";
    public string SchemaName => "treasury";
    public int MigrationOrder => 50;

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<TreasuryService>();
        services.AddScoped<ITreasuryService>(sp => sp.GetRequiredService<TreasuryService>());
        services.AddScoped<ISubledgerParityProvider>(sp => sp.GetRequiredService<TreasuryService>());
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/treasury");

        group.MapGet("/accounts", async (TreasuryService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListCashBankAccountsAsync(ct)));

        group.MapGet("/transactions", async (int? limit, TreasuryService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListRecentTransactionsAsync(limit ?? 50, ct)));

        group.MapPost("/accounts/seed-defaults", async (TreasuryService svc, CancellationToken ct) =>
            Results.Created("/api/v1/treasury/accounts", await svc.SeedDefaultCashBankAccountsAsync(ct)));

        group.MapPost("/receipts", async (RecordReceiptRequest req, TreasuryService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Created("/api/v1/treasury/receipts", await svc.RecordStandaloneReceiptAsync(
                req.CashBankAccountId, req.BusinessDate ?? clock.BusinessDate, req.Amount,
                req.CreditSystemRole, req.CounterpartyName, req.Description, req.OrRef, ct)));

        group.MapPost("/disbursements", async (RecordDisbursementRequest req, TreasuryService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Created("/api/v1/treasury/disbursements", await svc.RecordStandaloneDisbursementAsync(
                req.CashBankAccountId, req.BusinessDate ?? clock.BusinessDate, req.Amount,
                req.DebitSystemRole, req.PayeeName, req.Description, req.CvRef, ct)));

        group.MapPost("/transfers", async (RecordTransferRequest req, TreasuryService svc, IBusinessClock clock, CancellationToken ct) =>
        {
            var (outTx, inTx, jvId) = await svc.RecordInterAccountTransferAsync(
                req.FromAccountId, req.ToAccountId, req.BusinessDate ?? clock.BusinessDate,
                req.Amount, req.SlipRef, req.Remarks ?? string.Empty, ct);
            return Results.Created("/api/v1/treasury/transfers", new { outTx, inTx, journalEntryId = jvId });
        });

        group.MapGet("/reversals", async (string? status, TreasuryService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListTransactionReversalsAsync(status, ct)));

        group.MapPost("/transactions/{id:guid}/reverse-request", async (Guid id, ReverseTreasuryTxRequest req, TreasuryService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Created($"/api/v1/treasury/transactions/{id}/reverse-request", await svc.RequestTransactionReversalAsync(
                id, req.BusinessDate ?? clock.BusinessDate, req.Reason, ct)));

        group.MapPost("/transactions/{id:guid}/approve", async (Guid id, TreasuryService svc, CancellationToken ct) =>
            Results.Ok(await svc.ApproveTransactionReversalAsync(id, ct)));
    }

    public async Task EnsureSchemaAsync(NpgsqlConnection migrationConnection, string appRoleName, CancellationToken cancellationToken)
    {
        var sql = $"""
            CREATE SCHEMA IF NOT EXISTS treasury;
            CREATE SEQUENCE IF NOT EXISTS treasury.cash_tx_seq START 1;

            CREATE TABLE IF NOT EXISTS treasury.cash_bank_accounts (
                id UUID PRIMARY KEY,
                account_code TEXT NOT NULL UNIQUE,
                account_name TEXT NOT NULL,
                account_kind TEXT NOT NULL CHECK (account_kind IN ('CASH', 'BANK')),
                bank_name TEXT NULL,
                masked_account_number TEXT NULL,
                gl_account_id UUID NOT NULL UNIQUE,
                gl_system_role TEXT NOT NULL,
                opening_balance NUMERIC(14,2) NOT NULL DEFAULT 0,
                current_balance NUMERIC(14,2) NOT NULL DEFAULT 0,
                is_active BOOLEAN NOT NULL DEFAULT TRUE
            );

            CREATE TABLE IF NOT EXISTS treasury.cash_transactions (
                id UUID PRIMARY KEY,
                reference_no TEXT NOT NULL UNIQUE,
                business_date DATE NOT NULL,
                direction TEXT NOT NULL CHECK (direction IN ('RECEIPT', 'DISBURSEMENT', 'TRANSFER_IN', 'TRANSFER_OUT', 'OPENING')),
                cash_bank_account_id UUID NOT NULL REFERENCES treasury.cash_bank_accounts(id),
                amount NUMERIC(14,2) NOT NULL CHECK (amount > 0),
                counterparty_name TEXT NOT NULL,
                member_id UUID NULL,
                source_module TEXT NOT NULL,
                source_event_id TEXT NOT NULL,
                or_cv_ref TEXT NULL,
                journal_entry_id UUID NULL,
                recorded_by_user_id UUID NOT NULL,
                recorded_at_utc TIMESTAMPTZ NOT NULL
            );

            CREATE INDEX IF NOT EXISTS ix_cash_tx_account ON treasury.cash_transactions (cash_bank_account_id, business_date DESC);

            CREATE TABLE IF NOT EXISTS treasury.transaction_reversal_requests (
                id UUID PRIMARY KEY,
                transaction_id UUID NOT NULL REFERENCES treasury.cash_transactions(id),
                business_date DATE NOT NULL,
                reason TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('PENDING_APPROVAL', 'APPROVED', 'REJECTED')),
                prepared_by_user_id UUID NOT NULL,
                approved_by_user_id UUID NULL,
                reversal_journal_entry_id UUID NULL,
                created_at_utc TIMESTAMPTZ NOT NULL,
                decided_at_utc TIMESTAMPTZ NULL
            );

            CREATE UNIQUE INDEX IF NOT EXISTS ux_treasury_tx_rev_active
                ON treasury.transaction_reversal_requests (transaction_id)
                WHERE status IN ('PENDING_APPROVAL', 'APPROVED');

            GRANT USAGE ON SCHEMA treasury TO "{appRoleName}";
            GRANT USAGE, SELECT ON SEQUENCE treasury.cash_tx_seq TO "{appRoleName}";
            GRANT SELECT, INSERT, UPDATE ON treasury.cash_bank_accounts, treasury.transaction_reversal_requests TO "{appRoleName}";
            GRANT SELECT, INSERT ON treasury.cash_transactions TO "{appRoleName}";
            REVOKE UPDATE, DELETE, TRUNCATE ON treasury.cash_transactions FROM "{appRoleName}";
            REVOKE DELETE, TRUNCATE ON treasury.cash_bank_accounts, treasury.transaction_reversal_requests FROM "{appRoleName}";
            """;

        await using var cmd = migrationConnection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public sealed record RecordReceiptRequest(Guid CashBankAccountId, DateOnly? BusinessDate, decimal Amount, string CreditSystemRole, string CounterpartyName, string Description, string? OrRef);
    public sealed record RecordDisbursementRequest(Guid CashBankAccountId, DateOnly? BusinessDate, decimal Amount, string DebitSystemRole, string PayeeName, string Description, string? CvRef);
    public sealed record RecordTransferRequest(Guid FromAccountId, Guid ToAccountId, DateOnly? BusinessDate, decimal Amount, string? SlipRef, string? Remarks);
    public sealed record ReverseTreasuryTxRequest(DateOnly? BusinessDate, string Reason);
}
