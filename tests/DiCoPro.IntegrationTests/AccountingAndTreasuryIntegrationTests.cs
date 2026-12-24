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
    public async Task InterAccountTransferSymmetry_UnbalancedRejection_MakerCheckerReversal_And_Immutability()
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

        await TestHostFactory.CreateAndActivateStaffAsync(bhClient, bkClient, "bk_acct", "Bookkeeper", "BookkeeperPassword123!", CooperativeRoles.Bookkeeper);

        // 1. Complete onboarding to LIVE_OPERATIONS (COA + Treasury defaults + Pilot + Lock)
        var accounts = await TestHostFactory.CompleteOnboardingToLiveAsync(bhClient, bkClient);

        var cashOnHand = accounts.Single(a => a.AccountCode == "CASH_ON_HAND");
        var bankGeneral = accounts.Single(a => a.AccountCode == "BANK_GENERAL");

        // 2. Receive ₱6,300 cash on hand
        var recResp = await bhClient.PostJsonIdempotentAsync("/api/v1/treasury/receipts", new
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

        // 3. Inter-account Cash -> Bank transfers (₱2,700 + ₱1,800 = ₱4,500)
        var t1 = await bhClient.PostJsonIdempotentAsync("/api/v1/treasury/transfers", new
        {
            fromAccountId = cashOnHand.Id,
            toAccountId = bankGeneral.Id,
            businessDate = "2026-01-07",
            amount = 2700.00m,
            slipRef = "DEP-001",
            remarks = "Cash deposit to Bank - General"
        });
        Assert.Equal(HttpStatusCode.Created, t1.StatusCode);

        var t2 = await bhClient.PostJsonIdempotentAsync("/api/v1/treasury/transfers", new
        {
            fromAccountId = cashOnHand.Id,
            toAccountId = bankGeneral.Id,
            businessDate = "2026-07-02",
            amount = 1800.00m,
            slipRef = "DEP-002",
            remarks = "Second cash deposit to Bank - General"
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
        var badJv = await bkClient.PostJsonIdempotentAsync("/api/v1/accounting/journals/manual", new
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
        var draftJvResp = await bkClient.PostJsonIdempotentAsync("/api/v1/accounting/journals/manual", new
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

        var selfPost = await bkClient.PostIdempotentAsync($"/api/v1/accounting/journals/{draftJv.Id}/post");
        Assert.Equal(HttpStatusCode.Forbidden, selfPost.StatusCode);

        var postOk = await bhClient.PostIdempotentAsync($"/api/v1/accounting/journals/{draftJv.Id}/post");
        Assert.Equal(HttpStatusCode.OK, postOk.StatusCode);

        var revResp = await bkClient.PostJsonIdempotentAsync($"/api/v1/accounting/journals/{draftJv.Id}/reverse", new { reason = "Duplicate bill accrual" });
        Assert.Equal(HttpStatusCode.Created, revResp.StatusCode);
        var revDraft = await revResp.Content.ReadFromJsonAsync<JournalEntryDto>();
        Assert.Equal("DRAFT", revDraft!.Status);

        // Maker cannot self-post reversal draft (403); Branch Head posts it (200) -> original transitions to REVERSED & nets to 0.00!
        Assert.Equal(HttpStatusCode.Forbidden, (await bkClient.PostIdempotentAsync($"/api/v1/accounting/journals/{revDraft.Id}/post")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostIdempotentAsync($"/api/v1/accounting/journals/{revDraft.Id}/post")).StatusCode);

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
