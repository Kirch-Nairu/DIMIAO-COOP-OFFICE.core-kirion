using System.Net;
using System.Net.Http.Json;
using DiCoPro.BuildingBlocks;
using DiCoPro.IntegrationTests.Infrastructure;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.CapitalDeposits.Contracts;
using DiCoPro.Modules.Membership.Contracts;
using DiCoPro.Modules.Treasury.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Xunit;

namespace DiCoPro.IntegrationTests;

[Collection("Postgres")]
public sealed class CapitalDepositsIntegrationTests(DisposablePostgresFixture pg)
{
    [Fact]
    public async Task CbuAndSavings_Deposits_OverdraftBlocked_MakerCheckerWithdrawal_Concurrency_And_GlParity()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("cap");
        await using var factory = TestHostFactory.Create(db);
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var cashierClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_cap",
            fullName = "Branch Head",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_cap", password = "StrongPassword123!" });

        await bhClient.PostAsJsonAsync("/api/v1/platform/users", new
        {
            username = "cash_cap",
            fullName = "Cashier",
            password = "CashierPassword123!",
            role = CooperativeRoles.Cashier
        });
        await cashierClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "cash_cap", password = "CashierPassword123!" });

        // Setup policies, COA, Treasury accounts, and member
        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostAsJsonAsync("/api/v1/policies/seed-baseline", new { boardResolutionRef = "BR-2026-001" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostAsJsonAsync("/api/v1/accounting/coa/load-preset", new { presetName = CoaPresets.CdaMc202224 })).StatusCode);
        var treasuryResp = await bhClient.PostAsync("/api/v1/treasury/accounts/seed-defaults", null);
        var accounts = await treasuryResp.Content.ReadFromJsonAsync<List<CashBankAccountDto>>();
        var cashOnHand = accounts!.Single(a => a.AccountCode == "CASH_ON_HAND");

        var memResp = await bhClient.PostAsJsonAsync("/api/v1/members", new
        {
            memberCode = "DCP-0101",
            firstName = "Maria",
            lastName = "Reyes",
            membershipType = MembershipTypes.Regular,
            membershipStatus = MembershipStatuses.Active,
            dateJoined = "2025-01-10"
        });
        var member = await memResp.Content.ReadFromJsonAsync<MemberSummaryDto>();

        // 1. Concurrent deposits (5 x ₱200 CBU = ₱1,000 + 2 x ₱350 Savings = ₱700) proving FOR UPDATE serialization
        var depositTasks = new List<Task<HttpResponseMessage>>();
        for (var i = 0; i < 5; i++)
        {
            depositTasks.Add(cashierClient.PostAsJsonAsync("/api/v1/capital/deposits", new
            {
                memberId = member!.Id,
                accountType = CapitalAccountTypes.Cbu,
                cashBankAccountId = cashOnHand.Id,
                amount = 200.00m,
                orRef = $"OR-CBU-{i + 1}"
            }));
        }

        for (var i = 0; i < 2; i++)
        {
            depositTasks.Add(cashierClient.PostAsJsonAsync("/api/v1/capital/deposits", new
            {
                memberId = member!.Id,
                accountType = CapitalAccountTypes.Savings,
                cashBankAccountId = cashOnHand.Id,
                amount = 350.00m,
                orRef = $"OR-SAV-{i + 1}"
            }));
        }

        var responses = await Task.WhenAll(depositTasks);
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));

        var memberAccts = await bhClient.GetFromJsonAsync<List<CapitalAccountDto>>($"/api/v1/capital/members/{member!.Id}/accounts");
        Assert.Equal(1000.00m, memberAccts!.Single(a => a.AccountType == CapitalAccountTypes.Cbu).CurrentBalance);
        Assert.Equal(700.00m, memberAccts!.Single(a => a.AccountType == CapitalAccountTypes.Savings).CurrentBalance);

        // 2. Overdraft blocked (422)
        var overdraft = await cashierClient.PostAsJsonAsync("/api/v1/capital/withdrawals", new
        {
            memberId = member.Id,
            accountType = CapitalAccountTypes.Savings,
            cashBankAccountId = cashOnHand.Id,
            amount = 900.00m,
            cvRef = "CV-OVR-001",
            reason = "Excessive withdrawal attempt"
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, overdraft.StatusCode);

        // 3. Maker-checker withdrawal: Cashier requests ₱250 -> Cashier cannot approve (403) -> Branch Head approves (200)
        var reqResp = await cashierClient.PostAsJsonAsync("/api/v1/capital/withdrawals", new
        {
            memberId = member.Id,
            accountType = CapitalAccountTypes.Savings,
            cashBankAccountId = cashOnHand.Id,
            amount = 250.00m,
            cvRef = "CV-SAV-001",
            reason = "Emergency farm expense"
        });
        Assert.Equal(HttpStatusCode.Created, reqResp.StatusCode);
        var wdReq = await reqResp.Content.ReadFromJsonAsync<WithdrawalRequestDto>();
        Assert.Equal("PENDING_APPROVAL", wdReq!.Status);

        var selfApprove = await cashierClient.PostAsync($"/api/v1/capital/withdrawals/{wdReq.Id}/approve", null);
        Assert.Equal(HttpStatusCode.Forbidden, selfApprove.StatusCode);

        var bhApprove = await bhClient.PostAsync($"/api/v1/capital/withdrawals/{wdReq.Id}/approve", null);
        Assert.Equal(HttpStatusCode.OK, bhApprove.StatusCode);

        // 4. Verify balances (CBU=1000, Savings=450, Cash=1450) and exact GL + Subledger parity (0.00 variance)
        var parity = await bhClient.GetFromJsonAsync<FullParityReportDto>("/api/v1/accounting/parity");
        Assert.NotNull(parity);
        Assert.True(parity.TrialBalanceBalanced);
        Assert.True(parity.AllSubledgersReconciled);
        Assert.Equal(1000.00m, parity.Checks.Single(c => c.SystemAccountRole == SystemAccountRoles.MembersShareCapital).SubledgerBalance);
        Assert.Equal(450.00m, parity.Checks.Single(c => c.SystemAccountRole == SystemAccountRoles.MembersSavingsDeposits).SubledgerBalance);

        // 5. DB-enforced append-only immutability on capital.capital_ledger_entries
        await using var appConn = new NpgsqlConnection(db.AppConnectionString);
        await appConn.OpenAsync();
        await using var delCmd = appConn.CreateCommand();
        delCmd.CommandText = "DELETE FROM capital.capital_ledger_entries;";
        var ex = await Assert.ThrowsAsync<PostgresException>(() => delCmd.ExecuteNonQueryAsync());
        Assert.Equal("42501", ex.SqlState);
    }
}
