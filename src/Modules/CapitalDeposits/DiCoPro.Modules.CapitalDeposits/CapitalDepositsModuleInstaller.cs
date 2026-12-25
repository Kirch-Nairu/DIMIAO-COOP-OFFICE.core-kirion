using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.CapitalDeposits.Contracts;
using DiCoPro.Modules.CapitalDeposits.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DiCoPro.Modules.CapitalDeposits;

public sealed class CapitalDepositsModuleInstaller : IModuleInstaller
{
    public string ModuleName => "CapitalDeposits";
    public string SchemaName => "capital";
    public int MigrationOrder => 70;

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<CapitalDepositsService>();
        services.AddScoped<ICapitalDepositsService>(sp => sp.GetRequiredService<CapitalDepositsService>());
        services.AddScoped<ISubledgerParityProvider>(sp => sp.GetRequiredService<CapitalDepositsService>());
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/capital");

        group.MapGet("/balances", async (CapitalDepositsService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAllMemberBalancesAsync(ct)));

        group.MapGet("/members/{memberId:guid}/accounts", async (Guid memberId, CapitalDepositsService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetMemberAccountsAsync(memberId, ct)));

        group.MapGet("/members/{memberId:guid}/ledger", async (Guid memberId, int? limit, CapitalDepositsService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetMemberLedgerAsync(memberId, limit ?? 100, ct)));

        group.MapPost("/deposits", async (RecordDepositRequest req, CapitalDepositsService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Created("/api/v1/capital/deposits", await svc.RecordDepositAsync(
                req.MemberId, req.AccountType, req.CashBankAccountId, req.BusinessDate ?? clock.BusinessDate,
                req.Amount, req.OrRef, req.Remarks, ct)));

        group.MapPost("/adjustments", async (RecordAdjustmentRequest req, CapitalDepositsService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Created("/api/v1/capital/adjustments", await svc.RecordAdjustmentAsync(
                req.MemberId, req.AccountType, req.BusinessDate ?? clock.BusinessDate, req.Direction,
                req.Amount, req.CounterAccountId, req.BoardResolutionRef, req.Reason, ct)));

        group.MapGet("/withdrawals", async (string? status, CapitalDepositsService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListWithdrawalRequestsAsync(status, ct)));

        group.MapPost("/withdrawals", async (RequestWithdrawalRequest req, CapitalDepositsService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Created("/api/v1/capital/withdrawals", await svc.RequestWithdrawalAsync(
                req.MemberId, req.AccountType, req.CashBankAccountId, req.BusinessDate ?? clock.BusinessDate,
                req.Amount, req.CvRef, req.Reason, ct, req.BoardResolutionRef)));

        group.MapPost("/withdrawals/{id:guid}/approve", async (Guid id, CapitalDepositsService svc, CancellationToken ct) =>
            Results.Ok(await svc.ApproveWithdrawalAsync(id, ct)));

        group.MapPost("/withdrawals/{id:guid}/reject", async (Guid id, RejectWithdrawalRequest req, CapitalDepositsService svc, CancellationToken ct) =>
            Results.Ok(await svc.RejectWithdrawalAsync(id, req.Reason, ct)));

        group.MapGet("/reversals", async (string? status, CapitalDepositsService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListDepositReversalsAsync(status, ct)));

        group.MapPost("/entries/{entryId:guid}/reverse-request", async (Guid entryId, ReverseCapitalEntryRequest req, CapitalDepositsService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Created($"/api/v1/capital/entries/{entryId}/reverse-request", await svc.RequestDepositReversalAsync(
                entryId, req.BusinessDate ?? clock.BusinessDate, req.Reason, ct)));

        group.MapPost("/entries/{entryId:guid}/approve", async (Guid entryId, CapitalDepositsService svc, CancellationToken ct) =>
            Results.Ok(await svc.ApproveDepositReversalAsync(entryId, ct)));
    }

    public async Task EnsureSchemaAsync(NpgsqlConnection migrationConnection, string appRoleName, CancellationToken cancellationToken)
    {
        var sql = $"""
            CREATE SCHEMA IF NOT EXISTS capital;
            CREATE SEQUENCE IF NOT EXISTS capital.capital_tx_seq START 1;

            CREATE TABLE IF NOT EXISTS capital.capital_accounts (
                id UUID PRIMARY KEY,
                member_id UUID NOT NULL,
                account_type TEXT NOT NULL CHECK (account_type IN ('CBU', 'SAVINGS')),
                current_balance NUMERIC(14,2) NOT NULL DEFAULT 0 CHECK (current_balance >= 0),
                created_at_utc TIMESTAMPTZ NOT NULL,
                updated_at_utc TIMESTAMPTZ NOT NULL,
                UNIQUE (member_id, account_type)
            );

            CREATE TABLE IF NOT EXISTS capital.capital_ledger_entries (
                id UUID PRIMARY KEY,
                reference_no TEXT NOT NULL UNIQUE,
                account_id UUID NOT NULL REFERENCES capital.capital_accounts(id),
                member_id UUID NOT NULL,
                account_type TEXT NOT NULL CHECK (account_type IN ('CBU', 'SAVINGS')),
                business_date DATE NOT NULL,
                entry_type TEXT NOT NULL CHECK (entry_type IN ('DEPOSIT', 'WITHDRAWAL', 'ADJUSTMENT', 'LOAN_RETENTION_CREDIT', 'OPENING_BALANCE')),
                amount NUMERIC(14,2) NOT NULL CHECK (amount > 0),
                running_balance NUMERIC(14,2) NOT NULL CHECK (running_balance >= 0),
                or_cv_ref TEXT NULL,
                source_module TEXT NOT NULL,
                source_event_id TEXT NOT NULL,
                journal_entry_id UUID NULL,
                recorded_by_user_id UUID NOT NULL,
                recorded_at_utc TIMESTAMPTZ NOT NULL
            );

            CREATE INDEX IF NOT EXISTS ix_capital_ledger_member ON capital.capital_ledger_entries (member_id, recorded_at_utc DESC);

            CREATE TABLE IF NOT EXISTS capital.withdrawal_requests (
                id UUID PRIMARY KEY,
                account_id UUID NOT NULL REFERENCES capital.capital_accounts(id),
                member_id UUID NOT NULL,
                account_type TEXT NOT NULL CHECK (account_type IN ('CBU', 'SAVINGS')),
                cash_bank_account_id UUID NOT NULL,
                amount NUMERIC(14,2) NOT NULL CHECK (amount > 0),
                business_date DATE NOT NULL,
                cv_ref TEXT NULL,
                board_resolution_ref TEXT NULL,
                reason TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('PENDING_APPROVAL', 'APPROVED', 'REJECTED')),
                prepared_by_user_id UUID NOT NULL,
                approved_by_user_id UUID NULL,
                journal_entry_id UUID NULL,
                created_at_utc TIMESTAMPTZ NOT NULL,
                decided_at_utc TIMESTAMPTZ NULL
            );

            ALTER TABLE capital.withdrawal_requests ADD COLUMN IF NOT EXISTS board_resolution_ref TEXT NULL;

            CREATE TABLE IF NOT EXISTS capital.entry_reversal_requests (
                id UUID PRIMARY KEY,
                entry_id UUID NOT NULL REFERENCES capital.capital_ledger_entries(id),
                member_id UUID NOT NULL,
                account_type TEXT NOT NULL CHECK (account_type IN ('CBU', 'SAVINGS')),
                business_date DATE NOT NULL,
                reason TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('PENDING_APPROVAL', 'APPROVED', 'REJECTED')),
                prepared_by_user_id UUID NOT NULL,
                approved_by_user_id UUID NULL,
                reversal_journal_entry_id UUID NULL,
                created_at_utc TIMESTAMPTZ NOT NULL,
                decided_at_utc TIMESTAMPTZ NULL
            );

            CREATE UNIQUE INDEX IF NOT EXISTS ux_capital_entry_rev_active
                ON capital.entry_reversal_requests (entry_id)
                WHERE status IN ('PENDING_APPROVAL', 'APPROVED');

            GRANT USAGE ON SCHEMA capital TO "{appRoleName}";
            GRANT USAGE, SELECT ON SEQUENCE capital.capital_tx_seq TO "{appRoleName}";
            GRANT SELECT, INSERT, UPDATE ON capital.capital_accounts, capital.withdrawal_requests, capital.entry_reversal_requests TO "{appRoleName}";
            GRANT SELECT, INSERT ON capital.capital_ledger_entries TO "{appRoleName}";
            REVOKE UPDATE, DELETE, TRUNCATE ON capital.capital_ledger_entries FROM "{appRoleName}";
            REVOKE DELETE, TRUNCATE ON capital.capital_accounts, capital.withdrawal_requests, capital.entry_reversal_requests FROM "{appRoleName}";
            """;

        await using var cmd = migrationConnection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public sealed record RecordDepositRequest(Guid MemberId, string AccountType, Guid CashBankAccountId, DateOnly? BusinessDate, decimal Amount, string? OrRef, string? Remarks);
    public sealed record RecordAdjustmentRequest(Guid MemberId, string AccountType, DateOnly? BusinessDate, string Direction, decimal Amount, Guid CounterAccountId, string BoardResolutionRef, string Reason);
    public sealed record RequestWithdrawalRequest(Guid MemberId, string AccountType, Guid CashBankAccountId, DateOnly? BusinessDate, decimal Amount, string? CvRef, string Reason, string? BoardResolutionRef = null);
    public sealed record RejectWithdrawalRequest(string Reason);
    public sealed record ReverseCapitalEntryRequest(DateOnly? BusinessDate, string Reason);
}
