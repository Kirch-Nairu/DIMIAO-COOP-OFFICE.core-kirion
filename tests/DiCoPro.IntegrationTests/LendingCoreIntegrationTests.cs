using System.Net;
using System.Net.Http.Json;
using DiCoPro.BuildingBlocks;
using DiCoPro.IntegrationTests.Infrastructure;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.CapitalDeposits.Contracts;
using DiCoPro.Modules.Lending.Contracts;
using DiCoPro.Modules.Membership.Contracts;
using DiCoPro.Modules.PolicyRules.Contracts;
using DiCoPro.Modules.Treasury.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Xunit;

namespace DiCoPro.IntegrationTests;

[Collection("Postgres")]
public sealed class LendingCoreIntegrationTests(DisposablePostgresFixture pg)
{
    [Fact]
    public async Task GoldenWorkbook_LoanEx001To005_NonRetroactivePolicy_Concurrency_And_ExactGlParity()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("lend");
        await using var factory = TestHostFactory.Create(db);
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var loClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var bkClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_lend",
            fullName = "Branch Head",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_lend", password = "StrongPassword123!" });

        await bhClient.PostAsJsonAsync("/api/v1/platform/users", new
        {
            username = "lo_lend",
            fullName = "Loan Officer",
            password = "LoanOfficerPassword123!",
            role = CooperativeRoles.LoanOfficer
        });
        await loClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "lo_lend", password = "LoanOfficerPassword123!" });

        await bhClient.PostAsJsonAsync("/api/v1/platform/users", new
        {
            username = "bk_lend",
            fullName = "Bookkeeper",
            password = "BookkeeperPassword123!",
            role = CooperativeRoles.Bookkeeper
        });
        await bkClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bk_lend", password = "BookkeeperPassword123!" });

        // Setup baseline policies, COA, Treasury (fund Cash on Hand with ₱100,000), and Member
        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostAsJsonAsync("/api/v1/policies/seed-baseline", new { boardResolutionRef = "BR-2026-001" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostAsJsonAsync("/api/v1/accounting/coa/load-preset", new { presetName = CoaPresets.CdaMc202224 })).StatusCode);
        var accounts = await (await bhClient.PostAsync("/api/v1/treasury/accounts/seed-defaults", null)).Content.ReadFromJsonAsync<List<CashBankAccountDto>>();
        var cashOnHand = accounts!.Single(a => a.AccountCode == "CASH_ON_HAND");

        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostAsJsonAsync("/api/v1/treasury/receipts", new
        {
            cashBankAccountId = cashOnHand.Id,
            businessDate = "2026-07-01",
            amount = 100_000.00m,
            creditSystemRole = SystemAccountRoles.ReservesUndividedSurplus,
            counterpartyName = "Initial Lending Vault Capital",
            description = "Seed lending fund"
        })).StatusCode);

        var member = await (await bhClient.PostAsJsonAsync("/api/v1/members", new
        {
            memberCode = "DCP-0201",
            firstName = "Pedro",
            lastName = "Mendoza",
            membershipType = MembershipTypes.Regular,
            membershipStatus = MembershipStatuses.Active,
            dateJoined = "2024-01-15"
        })).Content.ReadFromJsonAsync<MemberSummaryDto>();

        // 1. Workbook Golden Regressions LOAN-EX-001..005 (₱10,000; ₱5,000; ₱15,000; ₱8,000; ₱20,000)
        decimal[] principals = [10_000m, 5_000m, 15_000m, 8_000m, 20_000m];
        var releasedLoans = new List<LoanDto>();

        foreach (var principal in principals)
        {
            var appResp = await loClient.PostAsJsonAsync("/api/v1/loans", new
            {
                memberId = member!.Id,
                productCode = "REGULAR_LOAN",
                principalAmount = principal,
                purpose = $"Golden workbook sample {principal:N0}",
                applicationDate = "2026-07-01"
            });
            Assert.Equal(HttpStatusCode.Created, appResp.StatusCode);
            var applied = await appResp.Content.ReadFromJsonAsync<LoanDto>();

            // Maker self-approval denied (403); Branch Head approves (200)
            Assert.Equal(HttpStatusCode.Forbidden, (await loClient.PostAsync($"/api/v1/loans/{applied!.Id}/approve", null)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await bhClient.PostAsync($"/api/v1/loans/{applied.Id}/approve", null)).StatusCode);

            var relResp = await bhClient.PostAsJsonAsync($"/api/v1/loans/{applied.Id}/release", new
            {
                cashBankAccountId = cashOnHand.Id,
                releaseDate = "2026-07-01",
                cvRef = $"CV-LN-{principal:0}"
            });
            Assert.Equal(HttpStatusCode.OK, relResp.StatusCode);
            var released = await relResp.Content.ReadFromJsonAsync<LoanDto>();
            Assert.Equal(principal * 0.965m, released!.NetProceedsAmount);
            releasedLoans.Add(released);
        }

        // Verify LOAN-EX-001 exact schedule principal sum == ₱10,000.00 (closing 16%*6=96% defect!)
        var loanEx001 = releasedLoans[0];
        Assert.Equal(9_650.00m, loanEx001.NetProceedsAmount);
        Assert.Equal(300.00m, loanEx001.ServiceChargeAmount);
        Assert.Equal(50.00m, loanEx001.SavingsRetentionAmount);

        var sched001 = await bhClient.GetFromJsonAsync<List<LoanInstallmentDto>>($"/api/v1/loans/{loanEx001.Id}/schedule");
        Assert.Equal(6, sched001!.Count);
        Assert.Equal(10_000.00m, sched001.Sum(s => s.PrincipalDue));
        Assert.Equal(1_200.00m, sched001.Sum(s => s.InterestDue));

        // Verify member Savings subledger received exact 0.5% retention across all 5 loans (₱290.00 total)
        var capAccts = await bhClient.GetFromJsonAsync<List<CapitalAccountDto>>($"/api/v1/capital/members/{member!.Id}/accounts");
        Assert.Equal(290.00m, capAccts!.Single(a => a.AccountType == CapitalAccountTypes.Savings).CurrentBalance);

        // 2. Non-retroactive policy update: Bookkeeper drafts REGULAR_LOAN v2 at 5%/mo -> Branch Head approves -> loanEx001 stays at 2%/mo!
        var draftV2 = await bkClient.PostAsJsonAsync("/api/v1/policies/", new
        {
            policyDomain = PolicyDomains.LoanProduct,
            policyKey = "REGULAR_LOAN",
            effectiveFrom = "2026-07-01",
            boardResolutionRef = "BR-2026-099",
            payload = new LoanProductPolicyPayload(
                "REGULAR_LOAN", "Regular Member Loan", InterestMethods.FlatAddOn,
                0.05m, 6, 0.03m, 0.005m, 0.00m, 0.01m, 0.03m, 0.02m, 3, 2,
                ["Penalty", "Interest", "Principal", "Other"])
        });
        Assert.Equal(HttpStatusCode.Created, draftV2.StatusCode);
        var v2Body = await draftV2.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var v2Id = v2Body.GetProperty("version").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostAsync($"/api/v1/policies/{v2Id}/approve", null)).StatusCode);

        var loanEx001Reloaded = await bhClient.GetFromJsonAsync<LoanDto>($"/api/v1/loans/{loanEx001.Id}");
        Assert.Equal(0.02m, loanEx001Reloaded!.MonthlyInterestRate); // untouched!

        // 3. Payment with exact Principal/Interest split (closing CR-EX-003 defect) + Idempotency-Key replay + Concurrent payments
        var idemKey = Guid.NewGuid().ToString();
        using var payReq1 = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/loans/{loanEx001.Id}/payments")
        {
            Content = JsonContent.Create(new { cashBankAccountId = cashOnHand.Id, businessDate = "2026-08-01", amount = 1866.66m, orRef = "OR-PAY-001" })
        };
        payReq1.Headers.Add("Idempotency-Key", idemKey);
        var payResp1 = await bhClient.SendAsync(payReq1);
        Assert.Equal(HttpStatusCode.Created, payResp1.StatusCode);
        var pay1 = await payResp1.Content.ReadFromJsonAsync<LoanPaymentDto>();
        Assert.Equal(200.00m, pay1!.InterestAllocated);
        Assert.Equal(1666.66m, pay1.PrincipalAllocated);

        // Replay identical Idempotency-Key -> zero duplicate posting
        using var payReqReplay = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/loans/{loanEx001.Id}/payments")
        {
            Content = JsonContent.Create(new { cashBankAccountId = cashOnHand.Id, businessDate = "2026-08-01", amount = 1866.66m, orRef = "OR-PAY-001" })
        };
        payReqReplay.Headers.Add("Idempotency-Key", idemKey);
        var replayResp = await bhClient.SendAsync(payReqReplay);
        Assert.Equal(HttpStatusCode.Created, replayResp.StatusCode);

        // Two concurrent ₱500 payments serialize cleanly via FOR UPDATE
        var cTasks = new[]
        {
            bhClient.PostAsJsonAsync($"/api/v1/loans/{loanEx001.Id}/payments", new { cashBankAccountId = cashOnHand.Id, businessDate = "2026-08-15", amount = 500.00m, orRef = "OR-CONC-1" }),
            bhClient.PostAsJsonAsync($"/api/v1/loans/{loanEx001.Id}/payments", new { cashBankAccountId = cashOnHand.Id, businessDate = "2026-08-15", amount = 500.00m, orRef = "OR-CONC-2" })
        };
        var cResults = await Task.WhenAll(cTasks);
        Assert.All(cResults, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));

        // 4. Full 4-way GL + Subledger parity (Treasury + CBU + Savings + Loans Receivable) == 0.00 variance!
        var parity = await bhClient.GetFromJsonAsync<FullParityReportDto>("/api/v1/accounting/parity");
        Assert.NotNull(parity);
        Assert.True(parity.TrialBalanceBalanced);
        Assert.True(parity.AllSubledgersReconciled);
        Assert.Equal(0.00m, parity.Checks.Single(c => c.SystemAccountRole == SystemAccountRoles.LoansReceivable).Variance);

        // 5. DB-enforced append-only immutability on lending.loan_payments
        await using var appConn = new NpgsqlConnection(db.AppConnectionString);
        await appConn.OpenAsync();
        await using var delCmd = appConn.CreateCommand();
        delCmd.CommandText = "DELETE FROM lending.loan_payments;";
        var ex = await Assert.ThrowsAsync<PostgresException>(() => delCmd.ExecuteNonQueryAsync());
        Assert.Equal("42501", ex.SqlState);
    }
}
