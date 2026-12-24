using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.Lending.Contracts;
using DiCoPro.Modules.Lending.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DiCoPro.Modules.Lending;

public sealed class LendingModuleInstaller : IModuleInstaller
{
    public string ModuleName => "Lending";
    public string SchemaName => "lending";
    public int MigrationOrder => 90;

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<LendingService>();
        services.AddScoped<ILendingService>(sp => sp.GetRequiredService<LendingService>());
        services.AddScoped<ISubledgerParityProvider>(sp => sp.GetRequiredService<LendingService>());
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/loans");

        group.MapGet("", async (Guid? memberId, string? status, LendingService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListLoansAsync(memberId, status, ct)));

        group.MapGet("/{id:guid}", async (Guid id, LendingService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetLoanByIdAsync(id, ct)));

        group.MapGet("/{id:guid}/schedule", async (Guid id, bool? includeSuperseded, LendingService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetLoanScheduleAsync(id, includeSuperseded ?? false, ct)));

        group.MapGet("/{id:guid}/payments", async (Guid id, LendingService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListLoanPaymentsAsync(id, ct)));

        group.MapPost("", async (ApplyLoanCommand cmd, LendingService svc, CancellationToken ct) =>
        {
            var created = await svc.ApplyLoanAsync(cmd, ct);
            return Results.Created($"/api/v1/loans/{created.Id}", created);
        });

        group.MapPost("/{id:guid}/approve", async (Guid id, LendingService svc, CancellationToken ct) =>
            Results.Ok(await svc.ApproveLoanAsync(id, ct)));

        group.MapPost("/{id:guid}/release", async (Guid id, ReleaseLoanRequest req, LendingService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Ok(await svc.ReleaseLoanAsync(id, req.CashBankAccountId, req.ReleaseDate ?? clock.BusinessDate, req.CvRef, ct)));

        group.MapPost("/{id:guid}/payments", async (Guid id, RecordLoanPaymentRequest req, LendingService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Created($"/api/v1/loans/{id}/payments", await svc.RecordLoanPaymentAsync(
                id, req.CashBankAccountId, req.BusinessDate ?? clock.BusinessDate, req.Amount, req.OrRef, ct)));
    }

    public async Task EnsureSchemaAsync(NpgsqlConnection migrationConnection, string appRoleName, CancellationToken cancellationToken)
    {
        var sql = $"""
            CREATE SCHEMA IF NOT EXISTS lending;
            CREATE SEQUENCE IF NOT EXISTS lending.loan_no_seq START 1;
            CREATE SEQUENCE IF NOT EXISTS lending.loan_pay_seq START 1;

            CREATE TABLE IF NOT EXISTS lending.loans (
                id UUID PRIMARY KEY,
                loan_no TEXT NOT NULL UNIQUE,
                member_id UUID NOT NULL,
                product_code TEXT NOT NULL,
                policy_version_id UUID NOT NULL,
                contract_policy_snapshot_jsonb JSONB NOT NULL,
                purpose TEXT NOT NULL,
                principal_amount NUMERIC(14,2) NOT NULL CHECK (principal_amount > 0),
                service_charge_amount NUMERIC(14,2) NOT NULL CHECK (service_charge_amount >= 0),
                savings_retention_amount NUMERIC(14,2) NOT NULL CHECK (savings_retention_amount >= 0),
                cbu_retention_amount NUMERIC(14,2) NOT NULL CHECK (cbu_retention_amount >= 0),
                net_proceeds_amount NUMERIC(14,2) NOT NULL CHECK (
                    net_proceeds_amount = principal_amount - service_charge_amount - savings_retention_amount - cbu_retention_amount
                    AND net_proceeds_amount > 0
                ),
                interest_method TEXT NOT NULL CHECK (interest_method IN ('FLAT_ADD_ON', 'DIMINISHING_BALANCE')),
                monthly_interest_rate NUMERIC(8,5) NOT NULL CHECK (monthly_interest_rate >= 0),
                term_months INT NOT NULL CHECK (term_months >= 1),
                remaining_principal NUMERIC(14,2) NOT NULL CHECK (remaining_principal >= 0),
                restructure_count INT NOT NULL DEFAULT 0,
                status TEXT NOT NULL CHECK (status IN ('APPLIED', 'APPROVED', 'ACTIVE', 'PAST_DUE', 'RESTRUCTURED', 'PAID_OFF', 'REJECTED')),
                application_date DATE NOT NULL,
                release_date DATE NULL,
                maturity_date DATE NULL,
                release_cash_bank_account_id UUID NULL,
                release_journal_entry_id UUID NULL,
                prepared_by_user_id UUID NOT NULL,
                approved_by_user_id UUID NULL,
                created_at_utc TIMESTAMPTZ NOT NULL,
                updated_at_utc TIMESTAMPTZ NOT NULL
            );

            CREATE INDEX IF NOT EXISTS ix_loans_member ON lending.loans (member_id);
            CREATE INDEX IF NOT EXISTS ix_loans_status ON lending.loans (status);

            CREATE TABLE IF NOT EXISTS lending.loan_schedule_versions (
                id UUID PRIMARY KEY,
                loan_id UUID NOT NULL REFERENCES lending.loans(id),
                version_no INT NOT NULL CHECK (version_no >= 1),
                schedule_reason TEXT NOT NULL,
                interest_method TEXT NOT NULL,
                monthly_interest_rate NUMERIC(8,5) NOT NULL,
                term_months INT NOT NULL,
                principal_base NUMERIC(14,2) NOT NULL,
                created_at_utc TIMESTAMPTZ NOT NULL,
                UNIQUE (loan_id, version_no)
            );

            CREATE TABLE IF NOT EXISTS lending.loan_installments (
                id UUID PRIMARY KEY,
                loan_id UUID NOT NULL REFERENCES lending.loans(id),
                schedule_version_id UUID NOT NULL REFERENCES lending.loan_schedule_versions(id),
                installment_no INT NOT NULL CHECK (installment_no >= 1),
                due_date DATE NOT NULL,
                principal_due NUMERIC(14,2) NOT NULL CHECK (principal_due >= 0),
                interest_due NUMERIC(14,2) NOT NULL CHECK (interest_due >= 0),
                principal_paid NUMERIC(14,2) NOT NULL DEFAULT 0 CHECK (principal_paid >= 0 AND principal_paid <= principal_due),
                interest_paid NUMERIC(14,2) NOT NULL DEFAULT 0 CHECK (interest_paid >= 0 AND interest_paid <= interest_due),
                penalty_assessed NUMERIC(14,2) NOT NULL DEFAULT 0 CHECK (penalty_assessed >= 0),
                penalty_paid NUMERIC(14,2) NOT NULL DEFAULT 0 CHECK (penalty_paid >= 0 AND penalty_paid <= penalty_assessed),
                is_superseded BOOLEAN NOT NULL DEFAULT FALSE
            );

            CREATE INDEX IF NOT EXISTS ix_loan_inst_loan ON lending.loan_installments (loan_id, is_superseded, due_date);

            CREATE TABLE IF NOT EXISTS lending.loan_payments (
                id UUID PRIMARY KEY,
                reference_no TEXT NOT NULL UNIQUE,
                loan_id UUID NOT NULL REFERENCES lending.loans(id),
                member_id UUID NOT NULL,
                cash_bank_account_id UUID NOT NULL,
                business_date DATE NOT NULL,
                amount_received NUMERIC(14,2) NOT NULL CHECK (amount_received > 0),
                penalty_allocated NUMERIC(14,2) NOT NULL DEFAULT 0 CHECK (penalty_allocated >= 0),
                interest_allocated NUMERIC(14,2) NOT NULL DEFAULT 0 CHECK (interest_allocated >= 0),
                principal_allocated NUMERIC(14,2) NOT NULL DEFAULT 0 CHECK (principal_allocated >= 0),
                or_ref TEXT NULL,
                journal_entry_id UUID NULL,
                recorded_by_user_id UUID NOT NULL,
                recorded_at_utc TIMESTAMPTZ NOT NULL,
                CHECK (amount_received = penalty_allocated + interest_allocated + principal_allocated)
            );

            CREATE TABLE IF NOT EXISTS lending.loan_payment_allocations (
                id UUID PRIMARY KEY,
                payment_id UUID NOT NULL REFERENCES lending.loan_payments(id),
                installment_id UUID NOT NULL REFERENCES lending.loan_installments(id),
                penalty_paid NUMERIC(14,2) NOT NULL DEFAULT 0,
                interest_paid NUMERIC(14,2) NOT NULL DEFAULT 0,
                principal_paid NUMERIC(14,2) NOT NULL DEFAULT 0
            );

            GRANT USAGE ON SCHEMA lending TO "{appRoleName}";
            GRANT USAGE, SELECT ON SEQUENCE lending.loan_no_seq, lending.loan_pay_seq TO "{appRoleName}";
            GRANT SELECT, INSERT, UPDATE ON lending.loans, lending.loan_schedule_versions, lending.loan_installments TO "{appRoleName}";
            GRANT SELECT, INSERT ON lending.loan_payments, lending.loan_payment_allocations TO "{appRoleName}";
            REVOKE UPDATE, DELETE, TRUNCATE ON lending.loan_payments, lending.loan_payment_allocations FROM "{appRoleName}";
            REVOKE DELETE, TRUNCATE ON lending.loans, lending.loan_schedule_versions, lending.loan_installments FROM "{appRoleName}";
            """;

        await using var cmd = migrationConnection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public sealed record ReleaseLoanRequest(Guid CashBankAccountId, DateOnly? ReleaseDate, string? CvRef);
    public sealed record RecordLoanPaymentRequest(Guid CashBankAccountId, DateOnly? BusinessDate, decimal Amount, string? OrRef);
}
