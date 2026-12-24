using System.Net;
using System.Net.Http.Json;
using DiCoPro.BuildingBlocks;
using DiCoPro.IntegrationTests.Infrastructure;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.Lending.Contracts;
using DiCoPro.Modules.Membership.Contracts;
using DiCoPro.Modules.Treasury.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Xunit;

namespace DiCoPro.IntegrationTests;

[Collection("Postgres")]
public sealed class LendingServicingIntegrationTests(DisposablePostgresFixture pg)
{
    [Fact]
    public async Task DerivedPastDueMonitor_ManualPenaltyReviewQueue_And_ImmutableLoanRestructure()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("serv");
        await using var factory = TestHostFactory.Create(db);
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var loClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_serv",
            fullName = "Branch Head",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_serv", password = "StrongPassword123!" });

        await TestHostFactory.CreateAndActivateStaffAsync(bhClient, loClient, "lo_serv", "Loan Officer", "LoanOfficerPassword123!", CooperativeRoles.LoanOfficer);

        var accounts = await TestHostFactory.CompleteOnboardingToLiveAsync(bhClient);
        var cashOnHand = accounts.Single(a => a.AccountCode == "CASH_ON_HAND");

        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostJsonIdempotentAsync("/api/v1/treasury/receipts", new
        {
            cashBankAccountId = cashOnHand.Id,
            businessDate = "2026-01-01",
            amount = 50_000.00m,
            creditSystemRole = SystemAccountRoles.ReservesUndividedSurplus,
            counterpartyName = "Lending Fund",
            description = "Seed fund"
        })).StatusCode);

        var member = await (await bhClient.PostAsJsonAsync("/api/v1/members", new
        {
            memberCode = "DCP-0301",
            firstName = "Rosa",
            lastName = "Villanueva",
            membershipType = MembershipTypes.Regular,
            membershipStatus = MembershipStatuses.Active,
            dateJoined = "2024-05-01"
        })).Content.ReadFromJsonAsync<MemberSummaryDto>();

        // Release a ₱10,500 loan on 2026-01-01 (6 months: due Feb 1, Mar 1, Apr 1, May 1, Jun 1, Jul 1)
        var applied = await (await loClient.PostJsonIdempotentAsync("/api/v1/loans", new
        {
            memberId = member!.Id,
            productCode = "REGULAR_LOAN",
            principalAmount = 10_500.00m,
            purpose = "Agri trading loan",
            applicationDate = "2026-01-01"
        })).Content.ReadFromJsonAsync<LoanDto>();

        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostIdempotentAsync($"/api/v1/loans/{applied!.Id}/approve")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{applied.Id}/release", new
        {
            cashBankAccountId = cashOnHand.Id,
            releaseDate = "2026-01-01",
            cvRef = "CV-SERV-001"
        })).StatusCode);

        // 1. Derived past-due monitor: As of 2026-03-15, BOTH Feb 1 & Mar 1 installments are overdue -> exact count == 2
        var pastDue = await loClient.GetFromJsonAsync<List<PastDueInstallmentDto>>("/api/v1/loans/servicing/past-due?asOfDate=2026-03-15");
        Assert.NotNull(pastDue);
        Assert.Equal(2, pastDue.Count);

        // 2. Manual Penalty Review Queue: Generate suggestions (zero silent auto-posting!)
        var genResp = await loClient.PostAsJsonAsync("/api/v1/loans/servicing/penalties/generate", new { asOfDate = "2026-03-15" });
        Assert.Equal(HttpStatusCode.Created, genResp.StatusCode);
        var suggestions = await genResp.Content.ReadFromJsonAsync<List<PenaltyReviewDto>>();
        Assert.Equal(2, suggestions!.Count);

        // Verify schedule penalty_assessed is STILL 0.00 before approval (zero silent auto-posting!)
        var schedBeforeApproval = await loClient.GetFromJsonAsync<List<LoanInstallmentDto>>($"/api/v1/loans/{applied.Id}/schedule");
        Assert.All(schedBeforeApproval!, s => Assert.Equal(0.00m, s.PenaltyAssessed));

        // Loan Officer approves penalty #1 -> flows to installment penalty_assessed
        var approvePen = await loClient.PostJsonIdempotentAsync($"/api/v1/loans/servicing/penalties/{suggestions[0].Id}/decide", new
        {
            decision = "APPROVED",
            reason = "Confirmed 42 days overdue"
        });
        Assert.Equal(HttpStatusCode.OK, approvePen.StatusCode);

        var schedAfterApproval = await loClient.GetFromJsonAsync<List<LoanInstallmentDto>>($"/api/v1/loans/{applied.Id}/schedule");
        Assert.Equal(suggestions[0].SuggestedAmount, schedAfterApproval![0].PenaltyAssessed);

        // Loan Officer cannot waive penalty #2 (403); Branch Head waives penalty #2 (dual-controlled, maker != checker!)
        var loWaive = await loClient.PostJsonIdempotentAsync($"/api/v1/loans/servicing/penalties/{suggestions[1].Id}/decide", new
        {
            decision = "WAIVED",
            reason = "Trying to waive"
        });
        Assert.Equal(HttpStatusCode.Forbidden, loWaive.StatusCode);

        var bhWaive = await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/servicing/penalties/{suggestions[1].Id}/decide", new
        {
            decision = "WAIVED",
            reason = "Typhoon crop relief waiver"
        });
        Assert.Equal(HttpStatusCode.OK, bhWaive.StatusCode);

        // 3. Restructure blocked when unpaid approved penalty / overdue interest remain unsettled
        var blockedByArrears = await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{applied.Id}/restructure", new
        {
            restructureDate = "2026-03-15",
            newTermMonths = 3,
            newMonthlyInterestRate = 0.02m,
            boardResolutionRef = "BR-2026-REST-01",
            reason = "Should fail before arrears cleared"
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blockedByArrears.StatusCode);

        // Settle the 2 overdue installments' penalty + interest + principal (or release a second clean loan for exact ₱10,500 balance test!)
        var cleanApplied = await (await loClient.PostJsonIdempotentAsync("/api/v1/loans", new
        {
            memberId = member.Id,
            productCode = "REGULAR_LOAN",
            principalAmount = 10_500.00m,
            purpose = "Restructure balance verification loan",
            applicationDate = "2026-03-01"
        })).Content.ReadFromJsonAsync<LoanDto>();
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostIdempotentAsync($"/api/v1/loans/{cleanApplied!.Id}/approve")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{cleanApplied.Id}/release", new
        {
            cashBankAccountId = cashOnHand.Id,
            releaseDate = "2026-03-01",
            cvRef = "CV-SERV-002"
        })).StatusCode);

        // Missing Board Resolution Ref rejected (422)
        var badRest = await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{cleanApplied.Id}/restructure", new
        {
            restructureDate = "2026-03-15",
            newTermMonths = 3,
            newMonthlyInterestRate = 0.02m,
            boardResolutionRef = "",
            reason = "Member hardship"
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badRest.StatusCode);

        // Restructure ₱10,500 remaining balance for 3 months @ 2%/mo -> exact ₱3,500 principal + ₱210 interest = ₱3,710/mo!
        var rest1Resp = await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{cleanApplied.Id}/restructure", new
        {
            restructureDate = "2026-03-15",
            newTermMonths = 3,
            newMonthlyInterestRate = 0.02m,
            boardResolutionRef = "BR-2026-REST-01",
            reason = "Harvest delay restructure"
        });
        Assert.Equal(HttpStatusCode.Created, rest1Resp.StatusCode);

        // Active schedule now has 3 rows @ ₱3,500 prin + ₱210 int = ₱3,710.00/mo, old 6 rows superseded!
        var activeSched = await bhClient.GetFromJsonAsync<List<LoanInstallmentDto>>($"/api/v1/loans/{cleanApplied.Id}/schedule?includeSuperseded=false");
        Assert.Equal(3, activeSched!.Count);
        Assert.All(activeSched, row =>
        {
            Assert.Equal(3_500.00m, row.PrincipalDue);
            Assert.Equal(210.00m, row.InterestDue);
            Assert.Equal(3_710.00m, row.PrincipalDue + row.InterestDue);
        });

        var fullSched = await bhClient.GetFromJsonAsync<List<LoanInstallmentDto>>($"/api/v1/loans/{cleanApplied.Id}/schedule?includeSuperseded=true");
        Assert.Equal(9, fullSched!.Count);
        Assert.Equal(6, fullSched.Count(r => r.IsSuperseded));

        // Second restructure succeeds; third restructure exceeds MaxRestructures (2) -> 422!
        var rest2Resp = await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{cleanApplied.Id}/restructure", new
        {
            restructureDate = "2026-04-01",
            newTermMonths = 3,
            newMonthlyInterestRate = 0.02m,
            boardResolutionRef = "BR-2026-REST-02",
            reason = "Second extension"
        });
        Assert.Equal(HttpStatusCode.Created, rest2Resp.StatusCode);

        var rest3Resp = await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{cleanApplied.Id}/restructure", new
        {
            restructureDate = "2026-04-15",
            newTermMonths = 3,
            newMonthlyInterestRate = 0.02m,
            boardResolutionRef = "BR-2026-REST-03",
            reason = "Exceeds max restructures"
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rest3Resp.StatusCode);

        // Verify GL parity remains 0.00 AND loan_restructures is append-only (42501 on DELETE)
        var parity = await bhClient.GetFromJsonAsync<FullParityReportDto>("/api/v1/accounting/parity");
        Assert.True(parity!.TrialBalanceBalanced);
        Assert.True(parity.AllSubledgersReconciled);

        await using var appConn = new NpgsqlConnection(db.AppConnectionString);
        await appConn.OpenAsync();
        await using var delCmd = appConn.CreateCommand();
        delCmd.CommandText = "DELETE FROM lending.loan_restructures;";
        var ex = await Assert.ThrowsAsync<PostgresException>(() => delCmd.ExecuteNonQueryAsync());
        Assert.Equal("42501", ex.SqlState);
    }
}
