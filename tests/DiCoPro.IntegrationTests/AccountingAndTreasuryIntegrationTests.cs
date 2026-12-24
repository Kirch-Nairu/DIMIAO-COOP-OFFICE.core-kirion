using System.Net;
using System.Net.Http.Json;
using DiCoPro.BuildingBlocks;
using DiCoPro.IntegrationTests.Infrastructure;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.Treasury.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Xunit;

namespace DiCoPro.IntegrationTests;

[Collection("Postgres")]
public sealed class AccountingAndTreasuryIntegrationTests(DisposablePostgresFixture pg)
{
    [Fact]
    public async Task BankEx001_002_TransferSymmetry_UnbalancedRejection_Reversal_And_Immutability()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("acct");
        await using var factory = TestHostFactory.Create(db);
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var bkClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_acct",
            fullName = "Branch Head",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_acct", password = "StrongPassword123!" });

        await bhClient.PostAsJsonAsync("/api/v1/platform/users", new
        {
            username = "bk_acct",
            fullName = "Bookkeeper",
            password = "BookkeeperPassword123!",
            role = CooperativeRoles.Bookkeeper
        });
        await bkClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bk_acct", password = "BookkeeperPassword123!" });

        // 1. Load CDA MC 2022-24 preset & seed 1:1 Treasury Cash/Bank accounts
        var coaResp = await bhClient.PostAsJsonAsync("/api/v1/accounting/coa/load-preset", new { presetName = CoaPresets.CdaMc202224 });
        Assert.Equal(HttpStatusCode.Created, coaResp.StatusCode);

        var accountsResp = await bhClient.PostAsync("/api/v1/treasury/accounts/seed-defaults", null);
        Assert.Equal(HttpStatusCode.Created, accountsResp.StatusCode);
        var accounts = await accountsResp.Content.ReadFromJsonAsync<List<CashBankAccountDto>>();
        Assert.NotNull(accounts);

        var cashOnHand = accounts.Single(a => a.AccountCode == "CASH_ON_HAND");
        var bankGeneral = accounts.Single(a => a.AccountCode == "BANK_GENERAL");

        // 2. Receive ₱6,300 cash on hand (mirrors V2 workbook CR-EX-001..004 total)
        var recResp = await bhClient.PostAsJsonAsync("/api/v1/treasury/receipts", new
        {
            cashBankAccountId = cashOnHand.Id,
            businessDate = "2026-07-01",
            amount = 6300.00m,
            creditSystemRole = SystemAccountRoles.OtherOperatingIncome,
            counterpartyName = "Member Collections Batch",
            description = "Sample cash receipts batch",
            orRef = "OR-BATCH-001"
        });
        Assert.Equal(HttpStatusCode.Created, recResp.StatusCode);

        // 3. Workbook Golden Regression: BANK-EX-001 (₱2,700) + BANK-EX-002 (₱1,800) = ₱4,500 Cash -> Bank transfers
        var t1 = await bhClient.PostAsJsonAsync("/api/v1/treasury/transfers", new
        {
            fromAccountId = cashOnHand.Id,
            toAccountId = bankGeneral.Id,
            businessDate = "2026-01-07",
            amount = 2700.00m,
            slipRef = "DEP-EX-001",
            remarks = "BANK-EX-001 Cash deposit to Bank - General"
        });
        Assert.Equal(HttpStatusCode.Created, t1.StatusCode);

        var t2 = await bhClient.PostAsJsonAsync("/api/v1/treasury/transfers", new
        {
            fromAccountId = cashOnHand.Id,
            toAccountId = bankGeneral.Id,
            businessDate = "2026-07-02",
            amount = 1800.00m,
            slipRef = "DEP-EX-002",
            remarks = "BANK-EX-002 Cash deposit to Bank - General"
        });
        Assert.Equal(HttpStatusCode.Created, t2.StatusCode);

        // Assert Cash on Hand = 6300 - 4500 = 1800, Bank General = +4500, and GL Parity Variance == 0.00!
        var updatedAccounts = await bhClient.GetFromJsonAsync<List<CashBankAccountDto>>("/api/v1/treasury/accounts");
        Assert.Equal(1800.00m, updatedAccounts!.Single(a => a.AccountCode == "CASH_ON_HAND").CurrentBalance);
        Assert.Equal(4500.00m, updatedAccounts!.Single(a => a.AccountCode == "BANK_GENERAL").CurrentBalance);

        var parity = await bhClient.GetFromJsonAsync<FullParityReportDto>("/api/v1/accounting/parity");
        Assert.NotNull(parity);
        Assert.True(parity.TrialBalanceBalanced);
        Assert.Equal(0.00m, parity.TrialBalanceDifference);
        Assert.True(parity.AllSubledgersReconciled);

        // 4. Unbalanced manual JV rejected (422)
        var badJv = await bkClient.PostAsJsonAsync("/api/v1/accounting/journals/manual", new
        {
            businessDate = "2026-07-10",
            description = "Broken unbalanced entry",
            lines = new[]
            {
                new { accountId = (Guid?)null, systemRole = SystemAccountRoles.OfficeAdminExpense, debit = 500.00m, credit = 0m },
                new { accountId = (Guid?)null, systemRole = SystemAccountRoles.AccountsPayable, debit = 0m, credit = 400.00m }
            }
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badJv.StatusCode);

        // 5. Balanced manual draft JV -> maker self-post denied (403) -> Branch Head posts -> Reverse symmetrically
        var draftJvResp = await bkClient.PostAsJsonAsync("/api/v1/accounting/journals/manual", new
        {
            businessDate = "2026-07-10",
            description = "Office electric bill accrual",
            lines = new[]
            {
                new { accountId = (Guid?)null, systemRole = SystemAccountRoles.OfficeAdminExpense, debit = 120.00m, credit = 0m },
                new { accountId = (Guid?)null, systemRole = SystemAccountRoles.AccountsPayable, debit = 0m, credit = 120.00m }
            }
        });
        Assert.Equal(HttpStatusCode.Created, draftJvResp.StatusCode);
        var draftJv = await draftJvResp.Content.ReadFromJsonAsync<JournalEntryDto>();
        Assert.Equal("DRAFT", draftJv!.Status);

        var selfPost = await bkClient.PostAsync($"/api/v1/accounting/journals/{draftJv.Id}/post", null);
        Assert.Equal(HttpStatusCode.Forbidden, selfPost.StatusCode);

        var postOk = await bhClient.PostAsync($"/api/v1/accounting/journals/{draftJv.Id}/post", null);
        Assert.Equal(HttpStatusCode.OK, postOk.StatusCode);

        var revResp = await bkClient.PostAsJsonAsync($"/api/v1/accounting/journals/{draftJv.Id}/reverse", new { reason = "Duplicate bill accrual" });
        Assert.Equal(HttpStatusCode.Created, revResp.StatusCode);

        var tbAfterRev = await bkClient.GetFromJsonAsync<TrialBalanceReportDto>("/api/v1/accounting/trial-balance");
        Assert.True(tbAfterRev!.IsBalanced);
        Assert.Equal(0.00m, tbAfterRev.Rows.Single(r => r.SystemRole == SystemAccountRoles.OfficeAdminExpense).NetDebitLessCredit);

        // 6. DB-enforced append-only immutability on journal_lines and cash_transactions
        await using var appConn = new NpgsqlConnection(db.AppConnectionString);
        await appConn.OpenAsync();
        await using var delLines = appConn.CreateCommand();
        delLines.CommandText = "DELETE FROM accounting.journal_lines;";
        var lineEx = await Assert.ThrowsAsync<PostgresException>(() => delLines.ExecuteNonQueryAsync());
        Assert.Equal("42501", lineEx.SqlState);

        await using var updTx = appConn.CreateCommand();
        updTx.CommandText = "UPDATE treasury.cash_transactions SET amount = 1;";
        var txEx = await Assert.ThrowsAsync<PostgresException>(() => updTx.ExecuteNonQueryAsync());
        Assert.Equal("42501", txEx.SqlState);
    }
}
