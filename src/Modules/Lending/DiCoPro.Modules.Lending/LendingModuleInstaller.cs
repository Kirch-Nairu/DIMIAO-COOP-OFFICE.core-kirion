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
        services.AddScoped<IMemberLoanObligationLookup, MemberLoanObligationLookup>();
        services.AddScoped<LoanServicingService>();
        services.AddScoped<ILendingServicingService>(sp => sp.GetRequiredService<LoanServicingService>());
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/loans");

        group.MapGet("", async (HttpContext http, Guid? memberId, string? status, string? search, int? page, int? pageSize, LendingService svc, CancellationToken ct) =>
        {
            var resolvedPage = Math.Max(1, page ?? 1);
            var resolvedSize = Math.Clamp(pageSize ?? 200, 1, 1000);
            var (items, totalCount) = await svc.ListLoansPagedAsync(memberId, status, search, resolvedPage, resolvedSize, ct);
            http.Response.Headers["X-Total-Count"] = totalCount.ToString();
            http.Response.Headers["X-Page"] = resolvedPage.ToString();
            http.Response.Headers["X-Page-Size"] = resolvedSize.ToString();
            return Results.Ok(items);
        });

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

        group.MapPost("/{id:guid}/reject", async (Guid id, RejectLoanRequest req, LendingService svc, CancellationToken ct) =>
            Results.Ok(await svc.RejectLoanAsync(id, req.Reason, ct)));

        group.MapPost("/{id:guid}/release", async (Guid id, ReleaseLoanRequest req, LendingService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Ok(await svc.ReleaseLoanAsync(id, req.CashBankAccountId, req.ReleaseDate ?? clock.BusinessDate, req.CvRef, ct, req.PnRef)));

        group.MapPost("/{id:guid}/under-collection", async (Guid id, UnderCollectionRequest? req, LendingService svc, CancellationToken ct) =>
            Results.Ok(await svc.MarkLoanUnderCollectionAsync(id, req?.Notes, ct)));

        group.MapPut("/{id:guid}/follow-up", async (Guid id, FollowUpRequest req, LendingService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Ok(await svc.UpdateLoanFollowUpAsync(id, req.FollowUpDate ?? clock.BusinessDate, req.Notes, ct)));

        group.MapPost("/{id:guid}/write-off", async (Guid id, WriteOffLoanRequest req, LendingService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Ok(await svc.WriteOffLoanAsync(id, req.BusinessDate ?? clock.BusinessDate, req.BoardResolutionRef, req.Reason, ct)));

        group.MapGet("/{id:guid}/early-payoff-quote", async (Guid id, DateOnly? payoffDate, LendingService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Ok(await svc.GetEarlyPayoffQuoteAsync(id, payoffDate ?? clock.BusinessDate, ct)));

        group.MapPost("/{id:guid}/early-payoff", async (Guid id, EarlyPayoffRequest req, LendingService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Created($"/api/v1/loans/{id}/payments", await svc.SettleEarlyFullPayoffAsync(
                id, req.CashBankAccountId, req.PayoffDate ?? clock.BusinessDate, req.OrRef, ct)));

        group.MapPost("/{id:guid}/payments", async (Guid id, RecordLoanPaymentRequest req, LendingService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Created($"/api/v1/loans/{id}/payments", await svc.RecordLoanPaymentAsync(
                id, req.CashBankAccountId, req.BusinessDate ?? clock.BusinessDate, req.Amount, req.OrRef, ct)));

        group.MapGet("/reversals", async (string? status, LendingService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListLoanPaymentReversalsAsync(status, ct)));

        group.MapPost("/{loanId:guid}/payments/{paymentId:guid}/reverse-request", async (Guid loanId, Guid paymentId, ReverseLoanPaymentRequest req, LendingService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Created($"/api/v1/loans/{loanId}/payments/{paymentId}/reverse-request", await svc.RequestLoanPaymentReversalAsync(
                loanId, paymentId, req.BusinessDate ?? clock.BusinessDate, req.Reason, ct)));

        group.MapPost("/{loanId:guid}/payments/{paymentId:guid}/approve", async (Guid loanId, Guid paymentId, LendingService svc, CancellationToken ct) =>
            Results.Ok(await svc.ApproveLoanPaymentReversalAsync(loanId, paymentId, ct)));

        group.MapGet("/servicing/past-due", async (DateOnly? asOfDate, LoanServicingService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Ok(await svc.GetPastDueMonitorAsync(asOfDate ?? clock.BusinessDate, ct)));

        group.MapGet("/servicing/penalties", async (string? status, LoanServicingService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListPenaltyReviewsAsync(status, ct)));

        group.MapPost("/servicing/penalties/generate", async (GeneratePenaltiesRequest? req, LoanServicingService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Created("/api/v1/loans/servicing/penalties", await svc.GeneratePenaltySuggestionsAsync(req?.AsOfDate ?? clock.BusinessDate, ct)));

        group.MapPost("/servicing/penalties/{reviewId:guid}/decide", async (Guid reviewId, DecidePenaltyRequest req, LoanServicingService svc, CancellationToken ct) =>
            Results.Ok(await svc.DecidePenaltyReviewAsync(reviewId, req.Decision, req.ApprovedAmount, req.Reason, ct)));

        group.MapGet("/{id:guid}/restructures", async (Guid id, LoanServicingService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListLoanRestructuresAsync(id, ct)));

        group.MapPost("/{id:guid}/restructure", async (Guid id, RestructureRequest req, LoanServicingService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Created($"/api/v1/loans/{id}/restructures", await svc.RestructureLoanAsync(new RestructureLoanCommand(
                id, req.RestructureDate ?? clock.BusinessDate, req.NewTermMonths, req.NewMonthlyInterestRate,
                req.InterestMethod, req.BoardResolutionRef, req.Reason, req.ArrearsMode), ct)));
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
                status TEXT NOT NULL CHECK (status IN ('APPLIED', 'APPROVED', 'ACTIVE', 'PAST_DUE', 'RESTRUCTURED', 'UNDER_COLLECTION', 'WRITTEN_OFF', 'PAID_OFF', 'REJECTED')),
                application_date DATE NOT NULL,
                release_date DATE NULL,
                maturity_date DATE NULL,
                release_cash_bank_account_id UUID NULL,
                release_journal_entry_id UUID NULL,
                pn_ref TEXT NULL,
                co_makers_jsonb JSONB NULL,
                collateral_notes TEXT NULL,
                payment_method TEXT NULL,
                other_charges NUMERIC(14,2) NOT NULL DEFAULT 0,
                last_follow_up_date DATE NULL,
                follow_up_notes TEXT NULL,
                prepared_by_user_id UUID NOT NULL,
                approved_by_user_id UUID NULL,
                created_at_utc TIMESTAMPTZ NOT NULL,
                updated_at_utc TIMESTAMPTZ NOT NULL
            );

            ALTER TABLE lending.loans ADD COLUMN IF NOT EXISTS pn_ref TEXT NULL;
            ALTER TABLE lending.loans ADD COLUMN IF NOT EXISTS co_makers_jsonb JSONB NULL;
            ALTER TABLE lending.loans ADD COLUMN IF NOT EXISTS collateral_notes TEXT NULL;
            ALTER TABLE lending.loans ADD COLUMN IF NOT EXISTS payment_method TEXT NULL;
            ALTER TABLE lending.loans ADD COLUMN IF NOT EXISTS other_charges NUMERIC(14,2) NOT NULL DEFAULT 0;
            ALTER TABLE lending.loans ADD COLUMN IF NOT EXISTS last_follow_up_date DATE NULL;
            ALTER TABLE lending.loans ADD COLUMN IF NOT EXISTS follow_up_notes TEXT NULL;
            ALTER TABLE lending.loans DROP CONSTRAINT IF EXISTS loans_status_check;
            ALTER TABLE lending.loans ADD CONSTRAINT loans_status_check CHECK (status IN ('APPLIED', 'APPROVED', 'ACTIVE', 'PAST_DUE', 'RESTRUCTURED', 'UNDER_COLLECTION', 'WRITTEN_OFF', 'PAID_OFF', 'REJECTED'));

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
                interest_rebated NUMERIC(14,2) NOT NULL DEFAULT 0,
                principal_paid NUMERIC(14,2) NOT NULL DEFAULT 0
            );

            ALTER TABLE lending.loan_payment_allocations ADD COLUMN IF NOT EXISTS interest_rebated NUMERIC(14,2) NOT NULL DEFAULT 0;

            CREATE TABLE IF NOT EXISTS lending.loan_penalty_reviews (
                id UUID PRIMARY KEY,
                loan_id UUID NOT NULL REFERENCES lending.loans(id),
                installment_id UUID NOT NULL REFERENCES lending.loan_installments(id),
                as_of_date DATE NOT NULL,
                billing_period_yyyymm TEXT NULL,
                penalty_basis TEXT NULL,
                days_past_due INT NOT NULL CHECK (days_past_due > 0),
                suggested_amount NUMERIC(14,2) NOT NULL CHECK (suggested_amount >= 0),
                approved_amount NUMERIC(14,2) NULL CHECK (approved_amount IS NULL OR approved_amount >= 0),
                status TEXT NOT NULL CHECK (status IN ('SUGGESTED', 'APPROVED', 'WAIVED', 'REJECTED')),
                reason TEXT NULL,
                prepared_by_user_id UUID NOT NULL,
                approved_by_user_id UUID NULL,
                created_at_utc TIMESTAMPTZ NOT NULL,
                decided_at_utc TIMESTAMPTZ NULL
            );

            ALTER TABLE lending.loan_penalty_reviews ADD COLUMN IF NOT EXISTS billing_period_yyyymm TEXT NULL;
            ALTER TABLE lending.loan_penalty_reviews ADD COLUMN IF NOT EXISTS penalty_basis TEXT NULL;

            CREATE TABLE IF NOT EXISTS lending.loan_restructures (
                id UUID PRIMARY KEY,
                loan_id UUID NOT NULL REFERENCES lending.loans(id),
                restructure_no INT NOT NULL CHECK (restructure_no >= 1),
                restructure_date DATE NOT NULL,
                balance_before NUMERIC(14,2) NOT NULL CHECK (balance_before > 0),
                new_principal_balance NUMERIC(14,2) NOT NULL CHECK (new_principal_balance > 0),
                new_term_months INT NOT NULL CHECK (new_term_months >= 1),
                new_monthly_interest_rate NUMERIC(8,5) NOT NULL CHECK (new_monthly_interest_rate >= 0),
                interest_method TEXT NOT NULL CHECK (interest_method IN ('FLAT_ADD_ON', 'DIMINISHING_BALANCE')),
                board_resolution_ref TEXT NOT NULL,
                reason TEXT NOT NULL,
                arrears_mode TEXT NOT NULL DEFAULT 'CASH_FIRST_ONLY',
                waived_interest NUMERIC(14,2) NOT NULL DEFAULT 0,
                waived_penalty NUMERIC(14,2) NOT NULL DEFAULT 0,
                capitalized_interest NUMERIC(14,2) NOT NULL DEFAULT 0,
                capitalized_penalty NUMERIC(14,2) NOT NULL DEFAULT 0,
                journal_entry_id UUID NULL,
                supersedes_schedule_version_id UUID NOT NULL REFERENCES lending.loan_schedule_versions(id),
                new_schedule_version_id UUID NOT NULL REFERENCES lending.loan_schedule_versions(id),
                prepared_by_user_id UUID NOT NULL,
                approved_by_user_id UUID NOT NULL,
                created_at_utc TIMESTAMPTZ NOT NULL,
                UNIQUE (loan_id, restructure_no)
            );

            ALTER TABLE lending.loan_restructures ADD COLUMN IF NOT EXISTS arrears_mode TEXT NOT NULL DEFAULT 'CASH_FIRST_ONLY';
            ALTER TABLE lending.loan_restructures ADD COLUMN IF NOT EXISTS waived_interest NUMERIC(14,2) NOT NULL DEFAULT 0;
            ALTER TABLE lending.loan_restructures ADD COLUMN IF NOT EXISTS waived_penalty NUMERIC(14,2) NOT NULL DEFAULT 0;
            ALTER TABLE lending.loan_restructures ADD COLUMN IF NOT EXISTS capitalized_interest NUMERIC(14,2) NOT NULL DEFAULT 0;
            ALTER TABLE lending.loan_restructures ADD COLUMN IF NOT EXISTS capitalized_penalty NUMERIC(14,2) NOT NULL DEFAULT 0;
            ALTER TABLE lending.loan_restructures ADD COLUMN IF NOT EXISTS journal_entry_id UUID NULL;

            CREATE TABLE IF NOT EXISTS lending.loan_payment_reversal_requests (
                id UUID PRIMARY KEY,
                payment_id UUID NOT NULL REFERENCES lending.loan_payments(id),
                loan_id UUID NOT NULL REFERENCES lending.loans(id),
                business_date DATE NOT NULL,
                reason TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('PENDING_APPROVAL', 'APPROVED', 'REJECTED')),
                prepared_by_user_id UUID NOT NULL,
                approved_by_user_id UUID NULL,
                reversal_journal_entry_id UUID NULL,
                created_at_utc TIMESTAMPTZ NOT NULL,
                decided_at_utc TIMESTAMPTZ NULL
            );

            CREATE UNIQUE INDEX IF NOT EXISTS ux_loan_pay_rev_active
                ON lending.loan_payment_reversal_requests (payment_id)
                WHERE status IN ('PENDING_APPROVAL', 'APPROVED');

            GRANT USAGE ON SCHEMA lending TO "{appRoleName}";
            GRANT USAGE, SELECT ON SEQUENCE lending.loan_no_seq, lending.loan_pay_seq TO "{appRoleName}";
            GRANT SELECT, INSERT, UPDATE ON lending.loans, lending.loan_schedule_versions, lending.loan_installments, lending.loan_penalty_reviews, lending.loan_payment_reversal_requests TO "{appRoleName}";
            GRANT SELECT, INSERT ON lending.loan_payments, lending.loan_payment_allocations, lending.loan_restructures TO "{appRoleName}";
            REVOKE UPDATE, DELETE, TRUNCATE ON lending.loan_payments, lending.loan_payment_allocations, lending.loan_restructures FROM "{appRoleName}";
            REVOKE DELETE, TRUNCATE ON lending.loans, lending.loan_schedule_versions, lending.loan_installments, lending.loan_penalty_reviews, lending.loan_payment_reversal_requests FROM "{appRoleName}";
            """;

        await using var cmd = migrationConnection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public sealed record RejectLoanRequest(string Reason);
    public sealed record ReleaseLoanRequest(Guid CashBankAccountId, DateOnly? ReleaseDate, string? CvRef, string? PnRef = null);
    public sealed record UnderCollectionRequest(string? Notes);
    public sealed record FollowUpRequest(DateOnly? FollowUpDate, string Notes);
    public sealed record WriteOffLoanRequest(DateOnly? BusinessDate, string BoardResolutionRef, string Reason);
    public sealed record EarlyPayoffRequest(Guid CashBankAccountId, DateOnly? PayoffDate, string? OrRef);
    public sealed record RecordLoanPaymentRequest(Guid CashBankAccountId, DateOnly? BusinessDate, decimal Amount, string? OrRef);
    public sealed record ReverseLoanPaymentRequest(DateOnly? BusinessDate, string Reason);
    public sealed record GeneratePenaltiesRequest(DateOnly? AsOfDate);
    public sealed record DecidePenaltyRequest(string Decision, decimal? ApprovedAmount, string Reason);
    public sealed record RestructureRequest(DateOnly? RestructureDate, int? NewTermMonths, decimal? NewMonthlyInterestRate, string? InterestMethod, string BoardResolutionRef, string Reason, string? ArrearsMode = null);
}
