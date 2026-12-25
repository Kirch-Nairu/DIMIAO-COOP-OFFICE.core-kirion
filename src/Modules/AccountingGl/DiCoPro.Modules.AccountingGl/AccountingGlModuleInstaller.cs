using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.AccountingGl.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DiCoPro.Modules.AccountingGl;

public sealed class AccountingGlModuleInstaller : IModuleInstaller
{
    public string ModuleName => "AccountingGl";
    public string SchemaName => "accounting";
    public int MigrationOrder => 40;

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<AccountingGlService>();
        services.AddScoped<IAccountingGlService>(sp => sp.GetRequiredService<AccountingGlService>());
        services.AddScoped<ISubledgerParityReportService, SubledgerParityReportService>();
        services.AddScoped<IChartOfAccountsRoleLookup, ChartOfAccountsRoleLookup>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/accounting");

        group.MapGet("/coa", async (AccountingGlService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListChartOfAccountsAsync(ct)));

        group.MapPost("/coa", async (CreateChartAccountRequest req, AccountingGlService svc, CancellationToken ct) =>
        {
            var created = await svc.CreateChartAccountAsync(req.AccountCode, req.LegacyAccountCode, req.AccountTitle, req.AccountType, req.NormalBalance, ct);
            return Results.Created($"/api/v1/accounting/coa/{created.Id}", created);
        });

        group.MapPost("/coa/load-preset", async (LoadCoaPresetRequest req, AccountingGlService svc, CancellationToken ct) =>
            Results.Created("/api/v1/accounting/coa", await svc.LoadCoaPresetAsync(req.PresetName, ct)));

        group.MapGet("/journals", async (int? limit, AccountingGlService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListJournalsAsync(limit ?? 100, ct)));

        group.MapGet("/journals/{id:guid}", async (Guid id, AccountingGlService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetJournalDetailAsync(id, ct)));

        group.MapPost("/journals/manual", async (CreateManualJournalRequest req, AccountingGlService svc, CancellationToken ct) =>
        {
            var entry = await svc.CreateManualDraftJournalAsync(req.BusinessDate, req.Description, req.Lines, ct);
            return Results.Created($"/api/v1/accounting/journals/{entry.Id}", entry);
        });

        group.MapPost("/journals/{id:guid}/post", async (Guid id, AccountingGlService svc, CancellationToken ct) =>
            Results.Ok(await svc.PostDraftJournalAsync(id, ct)));

        group.MapPost("/journals/{id:guid}/reverse", async (Guid id, ReverseJournalRequest req, AccountingGlService svc, CancellationToken ct) =>
            Results.Created("/api/v1/accounting/journals", await svc.ReversePostedJournalAsync(id, req.Reason, ct)));

        group.MapGet("/trial-balance", async (DateOnly? asOfDate, DateOnly? fromDate, DateOnly? toDate, AccountingGlService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetTrialBalanceAsync(asOfDate, fromDate, toDate, ct)));

        group.MapGet("/statements/financial-condition", async (DateOnly? asOfDate, AccountingGlService svc, IBusinessClock clock, CancellationToken ct) =>
            Results.Ok(await svc.GetFinancialConditionAsync(asOfDate ?? clock.BusinessDate, ct)));

        group.MapGet("/statements/operations", async (DateOnly? fromDate, DateOnly? toDate, AccountingGlService svc, IBusinessClock clock, CancellationToken ct) =>
        {
            var end = toDate ?? clock.BusinessDate;
            var start = fromDate ?? new DateOnly(end.Year, 1, 1);
            return Results.Ok(await svc.GetStatementOfOperationsAsync(start, end, ct));
        });

        group.MapGet("/accounts/{accountId:guid}/ledger", async (Guid accountId, DateOnly? fromDate, DateOnly? toDate, AccountingGlService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetAccountLedgerAsync(accountId, fromDate, toDate, ct)));

        group.MapGet("/periods", async (AccountingGlService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListFiscalPeriodsAsync(ct)));

        group.MapPost("/periods/close-request", async (ClosePeriodRequest req, AccountingGlService svc, CancellationToken ct) =>
        {
            var period = await svc.RequestClosePeriodAsync(req.PeriodYear, req.PeriodMonth, req.Notes, ct);
            return Results.Created($"/api/v1/accounting/periods/{period.Id}", period);
        });

        group.MapPost("/periods/{id:guid}/approve", async (Guid id, AccountingGlService svc, CancellationToken ct) =>
            Results.Ok(await svc.ApproveClosePeriodAsync(id, ct)));

        group.MapGet("/parity", async (ISubledgerParityReportService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetFullParityReportAsync(ct)));
    }

    public async Task EnsureSchemaAsync(NpgsqlConnection migrationConnection, string appRoleName, CancellationToken cancellationToken)
    {
        var sql = $"""
            CREATE SCHEMA IF NOT EXISTS accounting;
            CREATE SEQUENCE IF NOT EXISTS accounting.jv_voucher_seq START 1;

            CREATE TABLE IF NOT EXISTS accounting.chart_of_accounts (
                id UUID PRIMARY KEY,
                account_code TEXT NOT NULL UNIQUE,
                legacy_account_code TEXT NULL,
                account_title TEXT NOT NULL,
                account_type TEXT NOT NULL CHECK (account_type IN ('ASSET', 'LIABILITY', 'EQUITY', 'INCOME', 'EXPENSE')),
                normal_balance TEXT NOT NULL CHECK (normal_balance IN ('DEBIT', 'CREDIT')),
                system_role TEXT NULL UNIQUE,
                is_active BOOLEAN NOT NULL DEFAULT TRUE
            );

            CREATE TABLE IF NOT EXISTS accounting.journal_entries (
                id UUID PRIMARY KEY,
                voucher_no TEXT NOT NULL UNIQUE,
                business_date DATE NOT NULL,
                description TEXT NOT NULL,
                source_module TEXT NOT NULL,
                source_event_type TEXT NOT NULL,
                source_event_id TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('DRAFT', 'POSTED', 'REVERSED')),
                reverses_journal_entry_id UUID NULL REFERENCES accounting.journal_entries(id),
                prepared_by_user_id UUID NOT NULL,
                approved_by_user_id UUID NULL,
                recorded_at_utc TIMESTAMPTZ NOT NULL,
                posted_at_utc TIMESTAMPTZ NULL
            );

            CREATE TABLE IF NOT EXISTS accounting.journal_lines (
                id UUID PRIMARY KEY,
                journal_entry_id UUID NOT NULL REFERENCES accounting.journal_entries(id),
                line_no INT NOT NULL CHECK (line_no >= 1),
                account_id UUID NOT NULL REFERENCES accounting.chart_of_accounts(id),
                member_id UUID NULL,
                loan_id UUID NULL,
                debit NUMERIC(14,2) NOT NULL CHECK (debit >= 0),
                credit NUMERIC(14,2) NOT NULL CHECK (credit >= 0),
                memo TEXT NULL,
                CHECK ((debit > 0 AND credit = 0) OR (credit > 0 AND debit = 0))
            );

            CREATE INDEX IF NOT EXISTS ix_journal_lines_entry ON accounting.journal_lines (journal_entry_id);
            CREATE INDEX IF NOT EXISTS ix_journal_lines_account ON accounting.journal_lines (account_id);
            CREATE UNIQUE INDEX IF NOT EXISTS ux_journal_source_event_active
                ON accounting.journal_entries (source_module, source_event_type, source_event_id)
                WHERE status <> 'REVERSED';

            CREATE OR REPLACE FUNCTION accounting.enforce_balanced_posted_journal()
            RETURNS TRIGGER AS $$
            DECLARE
                total_dr NUMERIC(14,2);
                total_cr NUMERIC(14,2);
            BEGIN
                IF TG_OP = 'UPDATE' AND OLD.status IN ('POSTED', 'REVERSED') AND NEW.status = 'DRAFT' THEN
                    RAISE EXCEPTION 'Journal % cannot revert from % to DRAFT', NEW.voucher_no, OLD.status
                        USING ERRCODE = '23514';
                END IF;

                IF NEW.status = 'POSTED' THEN
                    SELECT COALESCE(SUM(debit), 0), COALESCE(SUM(credit), 0)
                    INTO total_dr, total_cr
                    FROM accounting.journal_lines
                    WHERE journal_entry_id = NEW.id;

                    IF total_dr <= 0 OR total_dr <> total_cr THEN
                        RAISE EXCEPTION 'Journal % cannot be POSTED while unbalanced (Dr=%, Cr=%)', NEW.voucher_no, total_dr, total_cr
                            USING ERRCODE = '23514';
                    END IF;
                END IF;
                RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;

            DROP TRIGGER IF EXISTS trg_enforce_balanced_posted_journal ON accounting.journal_entries;
            CREATE TRIGGER trg_enforce_balanced_posted_journal
                BEFORE INSERT OR UPDATE OF status ON accounting.journal_entries
                FOR EACH ROW
                EXECUTE FUNCTION accounting.enforce_balanced_posted_journal();

            CREATE OR REPLACE FUNCTION accounting.enforce_draft_only_line_insert()
            RETURNS TRIGGER AS $$
            DECLARE
                parent_status TEXT;
            BEGIN
                SELECT status INTO parent_status FROM accounting.journal_entries WHERE id = NEW.journal_entry_id;
                IF parent_status IS NULL OR parent_status <> 'DRAFT' THEN
                    RAISE EXCEPTION 'Cannot insert journal lines into non-DRAFT journal % (status=%)', NEW.journal_entry_id, COALESCE(parent_status, 'MISSING')
                        USING ERRCODE = '23514';
                END IF;
                RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;

            DROP TRIGGER IF EXISTS trg_enforce_draft_only_line_insert ON accounting.journal_lines;
            CREATE TRIGGER trg_enforce_draft_only_line_insert
                BEFORE INSERT ON accounting.journal_lines
                FOR EACH ROW
                EXECUTE FUNCTION accounting.enforce_draft_only_line_insert();

            CREATE TABLE IF NOT EXISTS accounting.fiscal_periods (
                id UUID PRIMARY KEY,
                period_year INT NOT NULL CHECK (period_year BETWEEN 2000 AND 2100),
                period_month INT NOT NULL CHECK (period_month BETWEEN 1 AND 12),
                status TEXT NOT NULL CHECK (status IN ('OPEN', 'PENDING_CLOSE', 'CLOSED')),
                notes TEXT NULL,
                prepared_by_user_id UUID NOT NULL,
                approved_by_user_id UUID NULL,
                created_at_utc TIMESTAMPTZ NOT NULL,
                closed_at_utc TIMESTAMPTZ NULL,
                UNIQUE (period_year, period_month)
            );

            GRANT USAGE ON SCHEMA accounting TO "{appRoleName}";
            GRANT USAGE, SELECT ON SEQUENCE accounting.jv_voucher_seq TO "{appRoleName}";
            GRANT SELECT, INSERT, UPDATE ON accounting.chart_of_accounts, accounting.journal_entries, accounting.fiscal_periods TO "{appRoleName}";
            GRANT SELECT, INSERT ON accounting.journal_lines TO "{appRoleName}";
            REVOKE UPDATE, DELETE, TRUNCATE ON accounting.journal_lines FROM "{appRoleName}";
            REVOKE DELETE, TRUNCATE ON accounting.journal_entries, accounting.chart_of_accounts, accounting.fiscal_periods FROM "{appRoleName}";
            """;

        await using var cmd = migrationConnection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public sealed record LoadCoaPresetRequest(string PresetName);
    public sealed record CreateChartAccountRequest(string AccountCode, string? LegacyAccountCode, string AccountTitle, string AccountType, string NormalBalance);
    public sealed record CreateManualJournalRequest(DateOnly BusinessDate, string Description, List<JournalLineInput> Lines);
    public sealed record ReverseJournalRequest(string Reason);
    public sealed record ClosePeriodRequest(int PeriodYear, int PeriodMonth, string? Notes);
}
