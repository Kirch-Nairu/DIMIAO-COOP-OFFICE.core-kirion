using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DiCoPro.BuildingBlocks;
using DiCoPro.Host.Operations;
using DiCoPro.IntegrationTests.Infrastructure;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.CapitalDeposits.Contracts;
using DiCoPro.Modules.CommercialPatronage.Contracts;
using DiCoPro.Modules.Lending.Contracts;
using DiCoPro.Modules.Membership.Contracts;
using DiCoPro.Modules.PlatformTenancy.Contracts;
using DiCoPro.Modules.PolicyRules.Contracts;
using DiCoPro.Modules.Treasury.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using UglyToad.PdfPig;
using Xunit;

namespace DiCoPro.IntegrationTests;

[Collection("Postgres")]
public sealed class CooperativeOperationsCompletenessIntegrationTests(DisposablePostgresFixture pg)
{
    [Fact]
    public async Task StaffLifecycleRecovery_Deactivate_Unlock_PasswordReset_MfaReset_And_SessionRevocation()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("staffrec");
        await using var factory = TestHostFactory.Create(db);
        using var adminClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var cashierClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        Assert.Equal(HttpStatusCode.Created, (await adminClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "admin_rec",
            fullName = "Branch Admin",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.PostAsJsonAsync("/api/v1/auth/login", new
        {
            username = "admin_rec",
            password = "StrongPassword123!"
        })).StatusCode);

        await TestHostFactory.CreateAndActivateStaffAsync(
            adminClient, cashierClient, "cashier_rec", "Office Cashier", "CashierInit123!", CooperativeRoles.Cashier);

        var users = await adminClient.GetFromJsonAsync<List<StaffUserDto>>("/api/v1/platform/users");
        var adminUser = users!.Single(u => u.Username == "admin_rec");
        var cashierUser = users!.Single(u => u.Username == "cashier_rec");

        // 1. Deactivate staff -> active session immediately revoked (401)!
        var deactResp = await adminClient.PutAsJsonAsync($"/api/v1/platform/users/{cashierUser.Id}", new
        {
            fullName = "Office Cashier",
            role = CooperativeRoles.Cashier,
            isActive = false
        });
        Assert.Equal(HttpStatusCode.OK, deactResp.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await cashierClient.GetAsync("/api/v1/auth/me")).StatusCode);

        // Reactivate staff
        Assert.Equal(HttpStatusCode.OK, (await adminClient.PutAsJsonAsync($"/api/v1/platform/users/{cashierUser.Id}", new
        {
            fullName = "Office Cashier Updated",
            role = CooperativeRoles.Cashier,
            isActive = true
        })).StatusCode);

        // 2. Trigger lockout (5 failed logins) -> admin unlocks -> login succeeds!
        for (var i = 0; i < 5; i++)
        {
            var badLogin = await cashierClient.PostAsJsonAsync("/api/v1/auth/login", new
            {
                username = "cashier_rec",
                password = "WrongPassword999!"
            });
            Assert.Equal(HttpStatusCode.Unauthorized, badLogin.StatusCode);
        }

        var lockedLogin = await cashierClient.PostAsJsonAsync("/api/v1/auth/login", new
        {
            username = "cashier_rec",
            password = "CashierInit123!Rot1!"
        });
        Assert.NotEqual(HttpStatusCode.OK, lockedLogin.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await adminClient.PostAsync($"/api/v1/platform/users/{cashierUser.Id}/unlock", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await cashierClient.PostAsJsonAsync("/api/v1/auth/login", new
        {
            username = "cashier_rec",
            password = "CashierInit123!Rot1!"
        })).StatusCode);

        // 3. Admin password reset revokes active session & enforces must_change_password!
        Assert.Equal(HttpStatusCode.OK, (await adminClient.PostAsJsonAsync($"/api/v1/platform/users/{cashierUser.Id}/reset-password", new
        {
            temporaryPassword = "TempResetPassword123!"
        })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await cashierClient.GetAsync("/api/v1/auth/me")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await cashierClient.PostAsJsonAsync("/api/v1/auth/login", new
        {
            username = "cashier_rec",
            password = "TempResetPassword123!"
        })).StatusCode);
        // Must change password blocks operational API with 403 until rotated
        Assert.Equal(HttpStatusCode.Forbidden, (await cashierClient.GetAsync("/api/v1/members")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await cashierClient.PostAsJsonAsync("/api/v1/auth/change-password", new
        {
            currentPassword = "TempResetPassword123!",
            newPassword = "RotatedStrongPassword999!"
        })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await cashierClient.GetAsync("/api/v1/auth/me")).StatusCode);

        // 4. Admin MFA reset: self-reset forbidden (403); resetting another user succeeds and revokes session (401)!
        var selfMfaReset = await adminClient.PostAsJsonAsync($"/api/v1/platform/users/{adminUser.Id}/reset-mfa", new
        {
            reason = "Self reset attempt should fail"
        });
        Assert.Equal(HttpStatusCode.Forbidden, selfMfaReset.StatusCode);

        var otherMfaReset = await adminClient.PostAsJsonAsync($"/api/v1/platform/users/{cashierUser.Id}/reset-mfa", new
        {
            reason = "Cashier lost mobile authenticator device; verified in person"
        });
        Assert.Equal(HttpStatusCode.OK, otherMfaReset.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await cashierClient.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task MemberEditing_25ColMultiLoanTradeArMigration_805MembersSearchPagination_And_SqlDashboardSummary()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("scale805");
        await using var factory = TestHostFactory.Create(db);
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var bkClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_scale",
            fullName = "Branch Head",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_scale", password = "StrongPassword123!" });
        await TestHostFactory.CreateAndActivateStaffAsync(bhClient, bkClient, "bk_scale", "Bookkeeper", "BookkeeperPass123!", CooperativeRoles.Bookkeeper);

        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostAsJsonAsync("/api/v1/policies/seed-baseline", new { boardResolutionRef = "BR-2026-001" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostAsJsonAsync("/api/v1/accounting/coa/load-preset", new { presetName = CoaPresets.CdaMc202224 })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostAsync("/api/v1/treasury/accounts/seed-defaults", null)).StatusCode);

        // Verify 25-column members template and multi-loan opening-loans template
        var memTemplate = await bhClient.GetStringAsync("/api/v1/migration/templates/members");
        Assert.Contains("spouse_next_of_kin,remarks", memTemplate);
        var loansTemplate = await bhClient.GetStringAsync("/api/v1/migration/templates/opening-loans");
        Assert.Contains("monthly_interest_rate", loansTemplate);

        // 15-member Pilot using 25-column Members CSV + 8-column Balances (with Opening Trade AR!) + Multi-Loan CSV (2nd loan for DCP-0001!)
        var pilotResp = await bhClient.PostAsJsonAsync("/api/v1/migration/pilot-import", new
        {
            cutOffDate = "2026-07-01",
            membersCsv = Build25ColMembersCsv(1, 15),
            openingBalancesCsv = Build8ColBalancesCsv(1, 15, tradeArPerMember: 100.00m),
            openingLoansCsv = "member_code,active_loan_no,loan_product_code,loan_remaining_principal,loan_remaining_term_months,monthly_interest_rate\n" +
                              "DCP-0001,LN-EXTRA-0001,DIMINISHING_LOAN,4000.00,6,0.015\n",
            cashBankCsv = "account_code,opening_balance\nCASH_ON_HAND,20000.00\nBANK_GENERAL,50000.00\n"
        });
        Assert.Equal(HttpStatusCode.Created, pilotResp.StatusCode);
        var pilotRes = await pilotResp.Content.ReadFromJsonAsync<MigrationImportResultDto>();
        Assert.Equal(15, pilotRes!.MembersImported);
        Assert.Equal(1500.00m, pilotRes.TotalOpeningTradeAr);
        Assert.True(pilotRes.ParityReport.TrialBalanceBalanced);
        Assert.True(pilotRes.ParityReport.AllSubledgersReconciled);

        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostAsJsonAsync("/api/v1/migration/pilot-signoff", new { notes = "25-col + multi-loan + Trade AR pilot verified." })).StatusCode);

        // Full cut-off import: remaining 790 members -> total 805 members!
        var fullResp = await bkClient.PostAsJsonAsync("/api/v1/migration/cutoff-import", new
        {
            cutOffDate = "2026-07-01",
            membersCsv = Build25ColMembersCsv(16, 805),
            openingBalancesCsv = Build8ColBalancesCsv(16, 805, tradeArPerMember: 0m),
            cashBankCsv = "account_code,opening_balance\nCASH_ON_HAND,80000.00\n"
        });
        Assert.Equal(HttpStatusCode.Created, fullResp.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostAsJsonAsync("/api/v1/migration/lock-opening-balances", new
        {
            boardResolutionRef = "BR-2026-SCALE-LOCK",
            remarks = "805 members locked"
        })).StatusCode);

        // 1. Server-side search & pagination finds member #805 beyond any 200/500 truncation!
        var pageResp = await bhClient.GetAsync("/api/v1/members?search=DCP-0805&page=1&pageSize=20");
        Assert.Equal(HttpStatusCode.OK, pageResp.StatusCode);
        Assert.Equal("1", pageResp.Headers.GetValues("X-Total-Count").Single());
        var foundList = await pageResp.Content.ReadFromJsonAsync<List<MemberSummaryDto>>();
        Assert.Single(foundList!);
        var member805 = foundList![0];
        Assert.Equal("DCP-0805", member805.MemberCode);

        // 2. Edit member #805: Associate -> Regular, then Withdrawn
        var editResp = await bhClient.PutAsJsonAsync($"/api/v1/members/{member805.Id}", new
        {
            firstName = "Member805",
            lastName = "Surname805",
            membershipType = MembershipTypes.Regular,
            membershipStatus = MembershipStatuses.Withdrawn,
            dateJoined = "2024-01-15",
            municipality = "Dimiao",
            province = "Bohol",
            remarks = "Upgraded then voluntarily withdrew",
            preserveMaskedPii = true
        });
        Assert.Equal(HttpStatusCode.OK, editResp.StatusCode);
        var edited = await editResp.Content.ReadFromJsonAsync<MemberProfileDto>();
        Assert.Equal(MembershipTypes.Regular, edited!.MembershipType);
        Assert.Equal(MembershipStatuses.Withdrawn, edited.MembershipStatus);

        // 3. Server-side SQL aggregate Dashboard Summary reports exact 805 members & exact CBU total (805 * 1000 = 805,000.00)!
        var dashJson = await bhClient.GetFromJsonAsync<JsonElement>("/api/v1/dashboard/summary");
        Assert.Equal(805, dashJson.GetProperty("members").GetProperty("totalMembers").GetInt32());
        Assert.Equal(804, dashJson.GetProperty("members").GetProperty("activeMembers").GetInt32());
        Assert.Equal(805_000.00m, dashJson.GetProperty("capital").GetProperty("totalCbuBalance").GetDecimal());
        Assert.Equal(1_500.00m, dashJson.GetProperty("commercial").GetProperty("openArTotal").GetDecimal());
        Assert.True(dashJson.GetProperty("parity").GetProperty("allSubledgersReconciled").GetBoolean());
    }

    [Fact]
    public async Task Ra9520CbuProtection_DebtOffset_And_PostOffsetCashWithdrawal()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("cbuprot");
        await using var factory = TestHostFactory.Create(db);
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var bkClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_cbu",
            fullName = "Branch Head",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_cbu", password = "StrongPassword123!" });
        await TestHostFactory.CreateAndActivateStaffAsync(bhClient, bkClient, "bk_cbu", "Bookkeeper", "BookkeeperPass123!", CooperativeRoles.Bookkeeper);

        var accounts = await TestHostFactory.CompleteOnboardingToLiveAsync(bhClient);
        var cash = accounts.Single(a => a.AccountCode == "CASH_ON_HAND");
        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostJsonIdempotentAsync("/api/v1/treasury/receipts", new
        {
            cashBankAccountId = cash.Id,
            businessDate = "2026-07-01",
            amount = 50_000.00m,
            creditSystemRole = SystemAccountRoles.ReservesUndividedSurplus,
            counterpartyName = "Capital Seed",
            description = "Seed cash"
        })).StatusCode);

        var member = await (await bhClient.PostAsJsonAsync("/api/v1/members", new
        {
            memberCode = "DCP-CBU-01",
            firstName = "Pedro",
            lastName = "Reyes",
            membershipType = MembershipTypes.Regular,
            membershipStatus = MembershipStatuses.Active,
            dateJoined = "2024-01-10"
        })).Content.ReadFromJsonAsync<MemberSummaryDto>();

        // Deposit ₱10,000 CBU
        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostJsonIdempotentAsync("/api/v1/capital/deposits", new
        {
            memberId = member!.Id,
            accountType = CapitalAccountTypes.Cbu,
            cashBankAccountId = cash.Id,
            businessDate = "2026-07-02",
            amount = 10_000.00m,
            orRef = "OR-CBU-SEED-01"
        })).StatusCode);

        // Release a ₱4,000 active loan to Pedro
        var loan = await (await bhClient.PostJsonIdempotentAsync("/api/v1/loans", new
        {
            memberId = member.Id,
            productCode = "REGULAR_LOAN",
            principalAmount = 4_000.00m,
            purpose = "Farm inputs",
            applicationDate = "2026-07-03"
        })).Content.ReadFromJsonAsync<LoanDto>();
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostIdempotentAsync($"/api/v1/loans/{loan!.Id}/approve")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{loan.Id}/release", new
        {
            cashBankAccountId = cash.Id,
            releaseDate = "2026-07-03",
            cvRef = "CV-CBU-LN-01",
            pnRef = "PN-CBU-LN-01"
        })).StatusCode);

        // 1. Active member with unpaid loan CANNOT withdraw CBU (422 RA 9520 protection)!
        var blockedActiveWd = await bkClient.PostJsonIdempotentAsync("/api/v1/capital/withdrawals", new
        {
            memberId = member.Id,
            accountType = CapitalAccountTypes.Cbu,
            cashBankAccountId = cash.Id,
            businessDate = "2026-07-05",
            amount = 2_000.00m,
            reason = "Attempted active withdrawal with loan",
            boardResolutionRef = "BR-2026-WD-01"
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blockedActiveWd.StatusCode);

        // 2. Mark member WITHDRAWN -> CBU cash release STILL blocked while unpaid loan > 0!
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PutAsJsonAsync($"/api/v1/members/{member.Id}", new
        {
            firstName = "Pedro",
            lastName = "Reyes",
            membershipType = MembershipTypes.Regular,
            membershipStatus = MembershipStatuses.Withdrawn,
            dateJoined = "2024-01-10",
            preserveMaskedPii = true
        })).StatusCode);

        // Also verify deposits to WITHDRAWN member are blocked (422)!
        var blockedDep = await bhClient.PostJsonIdempotentAsync("/api/v1/capital/deposits", new
        {
            memberId = member.Id,
            accountType = CapitalAccountTypes.Cbu,
            cashBankAccountId = cash.Id,
            businessDate = "2026-07-05",
            amount = 500.00m
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blockedDep.StatusCode);

        var blockedTermWd = await bkClient.PostJsonIdempotentAsync("/api/v1/capital/withdrawals", new
        {
            memberId = member.Id,
            accountType = CapitalAccountTypes.Cbu,
            cashBankAccountId = cash.Id,
            businessDate = "2026-07-05",
            amount = 10_000.00m,
            reason = "Termination CBU release prior to debt offset"
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blockedTermWd.StatusCode);

        // 3. Execute CBU Debt Offset (₱4,000 CBU -> settles ₱4,000 Loans Receivable atomically!)
        var offsetResp = await bhClient.PostJsonIdempotentAsync("/api/v1/capital/debt-offset", new
        {
            memberId = member.Id,
            targetType = "LOAN",
            targetId = loan.Id,
            amount = 4_000.00m,
            businessDate = "2026-07-06",
            boardResolutionRef = "BR-2026-OFFSET-01",
            reason = "RA 9520 membership termination loan debt offset"
        });
        Assert.Equal(HttpStatusCode.Created, offsetResp.StatusCode);

        // 4. Now that unpaid loans == 0.00, remaining ₱6,000 CBU can be withdrawn cleanly!
        var wdReqResp = await bkClient.PostJsonIdempotentAsync("/api/v1/capital/withdrawals", new
        {
            memberId = member.Id,
            accountType = CapitalAccountTypes.Cbu,
            cashBankAccountId = cash.Id,
            businessDate = "2026-07-06",
            amount = 6_000.00m,
            cvRef = "CV-CBU-TERM-01",
            reason = "Final CBU payout after debt offset"
        });
        Assert.Equal(HttpStatusCode.Created, wdReqResp.StatusCode);
        var wdReq = await wdReqResp.Content.ReadFromJsonAsync<WithdrawalRequestDto>();
        if (wdReq!.Status == "PENDING_APPROVAL")
        {
            Assert.Equal(HttpStatusCode.OK, (await bhClient.PostIdempotentAsync($"/api/v1/capital/withdrawals/{wdReq.Id}/approve")).StatusCode);
        }

        // Verify 0.00 5-way parity & TB balanced!
        var parity = await bhClient.GetFromJsonAsync<FullParityReportDto>("/api/v1/accounting/parity");
        Assert.True(parity!.TrialBalanceBalanced);
        Assert.Equal(0.00m, parity.TrialBalanceDifference);
        Assert.True(parity.AllSubledgersReconciled);
    }

    [Fact]
    public async Task LendingLifecycle_RestructureDualWaiverAndCapitalize_EarlyPayoffRebate_PenaltyDedup_Reject_And_WriteOff()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("lendfull");
        await using var factory = TestHostFactory.Create(db);
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var loClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_ln",
            fullName = "Branch Head",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_ln", password = "StrongPassword123!" });
        await TestHostFactory.CreateAndActivateStaffAsync(bhClient, loClient, "lo_ln", "Loan Officer", "LoanOfficerPass123!", CooperativeRoles.LoanOfficer);

        var accounts = await TestHostFactory.CompleteOnboardingToLiveAsync(bhClient);
        var cash = accounts.Single(a => a.AccountCode == "CASH_ON_HAND");
        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostJsonIdempotentAsync("/api/v1/treasury/receipts", new
        {
            cashBankAccountId = cash.Id,
            businessDate = "2026-01-05",
            amount = 200_000.00m,
            creditSystemRole = SystemAccountRoles.ReservesUndividedSurplus,
            counterpartyName = "Lending Pool",
            description = "Seed lending liquidity"
        })).StatusCode);

        // Configure REGULAR_LOAN policy with PRORATED_UNEARNED_REBATE and DUAL_WAIVER + CAPITALIZE restructure modes
        var policies = await bhClient.GetFromJsonAsync<List<PolicyVersionDto>>("/api/v1/policies?domain=LOAN_PRODUCT");
        var regPol = policies!.First(p => p.PolicyKey == "REGULAR_LOAN" && p.Status == "ACTIVE");
        var regPayload = JsonSerializer.Deserialize<LoanProductPolicyPayload>(regPol.PayloadJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var updatedPayload = regPayload with
        {
            EarlyPayoffMode = EarlyPayoffModes.ProratedUnearnedRebate,
            AllowedRestructureArrearsModes = [RestructureArrearsModes.CashFirstOnly, RestructureArrearsModes.DualWaiver, RestructureArrearsModes.Capitalize],
            MaxConcurrentActiveLoans = 5
        };
        var draftPolResp = await bhClient.PostAsJsonAsync("/api/v1/policies", new
        {
            policyDomain = "LOAN_PRODUCT",
            policyKey = "REGULAR_LOAN",
            effectiveFrom = "2026-01-01",
            boardResolutionRef = "BR-2026-LN-POL-02",
            payload = updatedPayload
        });
        Assert.Equal(HttpStatusCode.Created, draftPolResp.StatusCode);
        var draftPolJson = await draftPolResp.Content.ReadFromJsonAsync<JsonElement>();
        var draftPolStatus = draftPolJson.GetProperty("version").GetProperty("status").GetString();
        if (draftPolStatus == "PENDING_APPROVAL")
        {
            var draftPolId = draftPolJson.GetProperty("version").GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.OK, (await bhClient.PostAsync($"/api/v1/policies/{draftPolId}/approve", null)).StatusCode);
        }

        var member = await (await bhClient.PostAsJsonAsync("/api/v1/members", new
        {
            memberCode = "DCP-LN-01",
            firstName = "Lito",
            lastName = "Mendoza",
            membershipType = MembershipTypes.Regular,
            membershipStatus = MembershipStatuses.Active,
            dateJoined = "2024-01-10"
        })).Content.ReadFromJsonAsync<MemberSummaryDto>();

        // 1. Loan Reject on APPLIED loan
        var rejLoan = await (await loClient.PostJsonIdempotentAsync("/api/v1/loans", new
        {
            memberId = member!.Id,
            productCode = "REGULAR_LOAN",
            principalAmount = 5_000.00m,
            purpose = "Test reject",
            applicationDate = "2026-01-10"
        })).Content.ReadFromJsonAsync<LoanDto>();
        var rejResp = await bhClient.PostAsJsonAsync($"/api/v1/loans/{rejLoan!.Id}/reject", new { reason = "Incomplete farm collateral papers" });
        Assert.Equal(HttpStatusCode.OK, rejResp.StatusCode);
        Assert.Equal(LoanStatuses.Rejected, (await rejResp.Content.ReadFromJsonAsync<LoanDto>())!.Status);

        // 2. Early Full Payoff with PRORATED_UNEARNED_REBATE (released 2026-01-10 for 4 months, paid off 2026-02-10 -> months 2..4 unearned interest rebated!)
        var payoffLoan = await (await loClient.PostJsonIdempotentAsync("/api/v1/loans", new
        {
            memberId = member.Id,
            productCode = "REGULAR_LOAN",
            principalAmount = 10_000.00m,
            termMonths = 4,
            purpose = "Early payoff rebate test",
            applicationDate = "2026-01-10"
        })).Content.ReadFromJsonAsync<LoanDto>();
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostIdempotentAsync($"/api/v1/loans/{payoffLoan!.Id}/approve")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{payoffLoan.Id}/release", new
        {
            cashBankAccountId = cash.Id,
            releaseDate = "2026-01-10",
            cvRef = "CV-EARLY-01"
        })).StatusCode);

        var quote = await bhClient.GetFromJsonAsync<EarlyPayoffQuoteDto>($"/api/v1/loans/{payoffLoan.Id}/early-payoff-quote?payoffDate=2026-02-10");
        Assert.Equal(EarlyPayoffModes.ProratedUnearnedRebate, quote!.EarlyPayoffMode);
        Assert.True(quote.UnearnedInterestRebated > 0m);
        Assert.Equal(10_000.00m, quote.RemainingPrincipal);

        var payoffResp = await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{payoffLoan.Id}/early-payoff", new
        {
            cashBankAccountId = cash.Id,
            payoffDate = "2026-02-10",
            orRef = "OR-EARLY-01"
        });
        Assert.Equal(HttpStatusCode.Created, payoffResp.StatusCode);
        var paidLoan = await bhClient.GetFromJsonAsync<LoanDto>($"/api/v1/loans/{payoffLoan.Id}");
        Assert.Equal(LoanStatuses.PaidOff, paidLoan!.Status);
        Assert.Equal(0.00m, paidLoan.RemainingPrincipal);

        // 3. Delinquent loan #A: Penalty Queue deduplication + DUAL_WAIVER restructure
        var loanA = await (await loClient.PostJsonIdempotentAsync("/api/v1/loans", new
        {
            memberId = member.Id,
            productCode = "REGULAR_LOAN",
            principalAmount = 10_000.00m,
            termMonths = 4,
            purpose = "Dual waiver restructure test",
            applicationDate = "2026-01-10"
        })).Content.ReadFromJsonAsync<LoanDto>();
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostIdempotentAsync($"/api/v1/loans/{loanA!.Id}/approve")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{loanA.Id}/release", new
        {
            cashBankAccountId = cash.Id,
            releaseDate = "2026-01-10",
            cvRef = "CV-REST-A"
        })).StatusCode);

        // Run Generate Penalty Suggestions TWICE on 2026-06-15 -> 2nd run MUST create 0 duplicate suggestions!
        var gen1 = await (await loClient.PostAsJsonAsync("/api/v1/loans/servicing/penalties/generate", new { asOfDate = "2026-06-15" }))
            .Content.ReadFromJsonAsync<List<PenaltyReviewDto>>();
        Assert.NotEmpty(gen1!);
        var gen2 = await (await loClient.PostAsJsonAsync("/api/v1/loans/servicing/penalties/generate", new { asOfDate = "2026-06-15" }))
            .Content.ReadFromJsonAsync<List<PenaltyReviewDto>>();
        Assert.Empty(gen2!);

        // Restructure Loan A with DUAL_WAIVER
        var restWaiverResp = await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{loanA.Id}/restructure", new
        {
            restructureDate = "2026-06-15",
            newTermMonths = 6,
            boardResolutionRef = "BR-2026-WAIVER-01",
            reason = "Typhoon crop loss relief waiver",
            arrearsMode = RestructureArrearsModes.DualWaiver
        });
        Assert.Equal(HttpStatusCode.Created, restWaiverResp.StatusCode);

        // 4. Delinquent loan #B: CAPITALIZE restructure (folds unpaid overdue interest into new principal with balanced GL!)
        var loanB = await (await loClient.PostJsonIdempotentAsync("/api/v1/loans", new
        {
            memberId = member.Id,
            productCode = "REGULAR_LOAN",
            principalAmount = 8_000.00m,
            termMonths = 4,
            purpose = "Capitalize restructure test",
            applicationDate = "2026-01-10"
        })).Content.ReadFromJsonAsync<LoanDto>();
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostIdempotentAsync($"/api/v1/loans/{loanB!.Id}/approve")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{loanB.Id}/release", new
        {
            cashBankAccountId = cash.Id,
            releaseDate = "2026-01-10",
            cvRef = "CV-REST-B"
        })).StatusCode);

        var restCapResp = await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{loanB.Id}/restructure", new
        {
            restructureDate = "2026-06-15",
            newTermMonths = 6,
            boardResolutionRef = "BR-2026-CAP-01",
            reason = "Board-approved arrears capitalization",
            arrearsMode = RestructureArrearsModes.Capitalize
        });
        Assert.Equal(HttpStatusCode.Created, restCapResp.StatusCode);
        var loanBAfterCap = await bhClient.GetFromJsonAsync<LoanDto>($"/api/v1/loans/{loanB.Id}");
        Assert.True(loanBAfterCap!.RemainingPrincipal > 8_000.00m);

        // 5. Delinquent loan #C: Write-Off (Dr Bad Debt Expense / Cr Loans Receivable)
        var loanC = await (await loClient.PostJsonIdempotentAsync("/api/v1/loans", new
        {
            memberId = member.Id,
            productCode = "REGULAR_LOAN",
            principalAmount = 3_000.00m,
            termMonths = 4,
            purpose = "Write-off test",
            applicationDate = "2026-01-10"
        })).Content.ReadFromJsonAsync<LoanDto>();
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostIdempotentAsync($"/api/v1/loans/{loanC!.Id}/approve")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{loanC.Id}/release", new
        {
            cashBankAccountId = cash.Id,
            releaseDate = "2026-01-10",
            cvRef = "CV-WO-01"
        })).StatusCode);

        var woResp = await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{loanC.Id}/write-off", new
        {
            businessDate = "2026-06-20",
            boardResolutionRef = "BR-2026-WO-01",
            reason = "Uncollectible per Board resolution"
        });
        Assert.Equal(HttpStatusCode.OK, woResp.StatusCode);
        var woLoan = await woResp.Content.ReadFromJsonAsync<LoanDto>();
        Assert.Equal(LoanStatuses.WrittenOff, woLoan!.Status);
        Assert.Equal(0.00m, woLoan.RemainingPrincipal);

        // Final 5-way parity check after ALL lending lifecycle mutations!
        var parity = await bhClient.GetFromJsonAsync<FullParityReportDto>("/api/v1/accounting/parity");
        Assert.True(parity!.TrialBalanceBalanced);
        Assert.Equal(0.00m, parity.TrialBalanceDifference);
        Assert.True(parity.AllSubledgersReconciled);
    }

    [Fact]
    public async Task CoordinatedDualControlReversals_AllFourModules_PreserveZeroParity_And_BurnBirSerials()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("revburn");
        await using var factory = TestHostFactory.Create(db);
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var bkClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_rev",
            fullName = "Branch Head",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_rev", password = "StrongPassword123!" });
        await TestHostFactory.CreateAndActivateStaffAsync(bhClient, bkClient, "bk_rev", "Bookkeeper", "BookkeeperPass123!", CooperativeRoles.Bookkeeper);

        var accounts = await TestHostFactory.CompleteOnboardingToLiveAsync(bhClient, bkClient);
        var cash = accounts.Single(a => a.AccountCode == "CASH_ON_HAND");
        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostJsonIdempotentAsync("/api/v1/treasury/receipts", new
        {
            cashBankAccountId = cash.Id,
            businessDate = "2026-07-01",
            amount = 100_000.00m,
            creditSystemRole = SystemAccountRoles.ReservesUndividedSurplus,
            counterpartyName = "Liquidity",
            description = "Seed cash"
        })).StatusCode);

        var catalog = await (await bhClient.PostAsync("/api/v1/commercial/catalog/seed-defaults", null)).Content.ReadFromJsonAsync<List<CatalogItemDto>>();
        var rice = catalog!.Single(c => c.ItemCode == "BUKID_RICE");

        var member = await (await bhClient.PostAsJsonAsync("/api/v1/members", new
        {
            memberCode = "DCP-REV-01",
            firstName = "Rosa",
            lastName = "Villanueva",
            membershipType = MembershipTypes.Regular,
            membershipStatus = MembershipStatuses.Active,
            dateJoined = "2024-01-10"
        })).Content.ReadFromJsonAsync<MemberSummaryDto>();

        // 1. CBU Deposit with BIR OR -> Maker-Checker Reversal -> BIR OR permanently VOIDED (409 on reuse!)
        var dep = await (await bkClient.PostJsonIdempotentAsync("/api/v1/capital/deposits", new
        {
            memberId = member!.Id,
            accountType = CapitalAccountTypes.Cbu,
            cashBankAccountId = cash.Id,
            businessDate = "2026-07-02",
            amount = 2_000.00m,
            orRef = "OR-BURN-CAP-01"
        })).Content.ReadFromJsonAsync<CapitalLedgerEntryDto>();
        Assert.Equal(HttpStatusCode.Created, (await bkClient.PostJsonIdempotentAsync($"/api/v1/capital/entries/{dep!.Id}/reverse-request", new
        {
            businessDate = "2026-07-02",
            reason = "Wrong deposit amount encoded"
        })).StatusCode);
        // Self-approval blocked (smallBranchOverride is false because bkClient prepared cutoff!)
        Assert.Equal(HttpStatusCode.Forbidden, (await bkClient.PostIdempotentAsync($"/api/v1/capital/entries/{dep.Id}/approve")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostIdempotentAsync($"/api/v1/capital/entries/{dep.Id}/approve")).StatusCode);
        // Reusing burned OR returns 409 Conflict!
        Assert.Equal(HttpStatusCode.Conflict, (await bkClient.PostJsonIdempotentAsync("/api/v1/capital/deposits", new
        {
            memberId = member.Id,
            accountType = CapitalAccountTypes.Cbu,
            cashBankAccountId = cash.Id,
            businessDate = "2026-07-02",
            amount = 1_000.00m,
            orRef = "OR-BURN-CAP-01"
        })).StatusCode);

        // 2. Loan Payment with BIR OR -> Maker-Checker Reversal -> BIR OR permanently VOIDED!
        var loan = await (await bkClient.PostJsonIdempotentAsync("/api/v1/loans", new
        {
            memberId = member.Id,
            productCode = "REGULAR_LOAN",
            principalAmount = 10_000.00m,
            purpose = "Reversal test",
            applicationDate = "2026-07-01"
        })).Content.ReadFromJsonAsync<LoanDto>();
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostIdempotentAsync($"/api/v1/loans/{loan!.Id}/approve")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{loan.Id}/release", new
        {
            cashBankAccountId = cash.Id,
            releaseDate = "2026-07-01",
            cvRef = "CV-REV-LN-01"
        })).StatusCode);

        var pay = await (await bkClient.PostJsonIdempotentAsync($"/api/v1/loans/{loan.Id}/payments", new
        {
            cashBankAccountId = cash.Id,
            businessDate = "2026-07-05",
            amount = 2_700.00m,
            orRef = "OR-BURN-LP-01"
        })).Content.ReadFromJsonAsync<LoanPaymentDto>();
        Assert.Equal(HttpStatusCode.Created, (await bkClient.PostJsonIdempotentAsync($"/api/v1/loans/{loan.Id}/payments/{pay!.Id}/reverse-request", new
        {
            businessDate = "2026-07-05",
            reason = "Posted to wrong borrower loan"
        })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostIdempotentAsync($"/api/v1/loans/{loan.Id}/payments/{pay.Id}/approve")).StatusCode);
        // Reusing burned Loan Payment OR returns 409 Conflict!
        Assert.Equal(HttpStatusCode.Conflict, (await bkClient.PostJsonIdempotentAsync($"/api/v1/loans/{loan.Id}/payments", new
        {
            cashBankAccountId = cash.Id,
            businessDate = "2026-07-05",
            amount = 2_700.00m,
            orRef = "OR-BURN-LP-01"
        })).StatusCode);

        // 3. Commercial Invoice with BIR OR -> Maker-Checker Void -> VOIDED + BIR OR permanently VOIDED!
        var inv = await (await bkClient.PostJsonIdempotentAsync("/api/v1/commercial/invoices", new
        {
            memberId = member.Id,
            itemId = rice.Id,
            businessDate = "2026-07-05",
            quantity = 2.0m,
            amountPaid = 1_000.00m,
            cashBankAccountId = cash.Id,
            orSiRef = "OR-BURN-COM-01"
        })).Content.ReadFromJsonAsync<PatronageInvoiceDto>();
        Assert.Equal(HttpStatusCode.Created, (await bkClient.PostJsonIdempotentAsync($"/api/v1/commercial/invoices/{inv!.Id}/void-request", new
        {
            businessDate = "2026-07-05",
            reason = "Cancelled rice order"
        })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostIdempotentAsync($"/api/v1/commercial/invoices/{inv.Id}/approve")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await bkClient.PostJsonIdempotentAsync("/api/v1/commercial/invoices", new
        {
            memberId = member.Id,
            itemId = rice.Id,
            businessDate = "2026-07-05",
            quantity = 1.0m,
            amountPaid = 500.00m,
            cashBankAccountId = cash.Id,
            orSiRef = "OR-BURN-COM-01"
        })).StatusCode);

        // 4. Treasury Standalone Disbursement with CV -> Maker-Checker Reversal -> CV permanently VOIDED!
        var trTx = await (await bkClient.PostJsonIdempotentAsync("/api/v1/treasury/disbursements", new
        {
            cashBankAccountId = cash.Id,
            businessDate = "2026-07-05",
            amount = 750.00m,
            debitSystemRole = SystemAccountRoles.OfficeAdminExpense,
            payeeName = "Office Supply Store",
            description = "Wrong CV entry",
            cvRef = "CV-BURN-TR-01"
        })).Content.ReadFromJsonAsync<CashTransactionDto>();
        Assert.Equal(HttpStatusCode.Created, (await bkClient.PostJsonIdempotentAsync($"/api/v1/treasury/transactions/{trTx!.Id}/reverse-request", new
        {
            businessDate = "2026-07-05",
            reason = "Duplicate vendor disbursement"
        })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostIdempotentAsync($"/api/v1/treasury/transactions/{trTx.Id}/approve")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await bkClient.PostJsonIdempotentAsync("/api/v1/treasury/disbursements", new
        {
            cashBankAccountId = cash.Id,
            businessDate = "2026-07-05",
            amount = 750.00m,
            debitSystemRole = SystemAccountRoles.OfficeAdminExpense,
            payeeName = "Office Supply Store",
            description = "Attempted reuse of voided CV",
            cvRef = "CV-BURN-TR-01"
        })).StatusCode);

        // Final 5-way parity after all 4 coordinated reversals: EXACT 0.00!
        var parity = await bhClient.GetFromJsonAsync<FullParityReportDto>("/api/v1/accounting/parity");
        Assert.True(parity!.TrialBalanceBalanced);
        Assert.Equal(0.00m, parity.TrialBalanceDifference);
        Assert.True(parity.AllSubledgersReconciled);
    }

    [Fact]
    public async Task AccountingTreasuryControls_NonDefaultExpenses_PeriodLock_CdaStatements_CashCount_BankRecon_EnrichedPdfs_And_AuditedExports()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("acctm34");
        await using var factory = TestHostFactory.Create(db);
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var bkClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var cashierClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_m34",
            fullName = "Branch Head",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_m34", password = "StrongPassword123!" });
        await TestHostFactory.CreateAndActivateStaffAsync(bhClient, bkClient, "bk_m34", "Bookkeeper", "BookkeeperPass123!", CooperativeRoles.Bookkeeper);
        await TestHostFactory.CreateAndActivateStaffAsync(bhClient, cashierClient, "cash_m34", "Cashier", "CashierPass123!", CooperativeRoles.Cashier);

        var accounts = await TestHostFactory.CompleteOnboardingToLiveAsync(bhClient, bkClient);
        var cash = accounts.Single(a => a.AccountCode == "CASH_ON_HAND");
        var bank = accounts.Single(a => a.AccountCode == "BANK_GENERAL");

        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostJsonIdempotentAsync("/api/v1/treasury/receipts", new
        {
            cashBankAccountId = cash.Id,
            businessDate = "2026-07-01",
            amount = 100_000.00m,
            creditSystemRole = SystemAccountRoles.ReservesUndividedSurplus,
            counterpartyName = "Seed",
            description = "Seed cash"
        })).StatusCode);

        // 1. Disburse standalone expenses against Utilities (50230) & Salaries (50210) using counterAccountId!
        var coa = await bhClient.GetFromJsonAsync<List<ChartAccountDto>>("/api/v1/accounting/coa");
        var utilitiesAcct = coa!.Single(c => c.AccountCode == "50230");
        var salariesAcct = coa!.Single(c => c.AccountCode == "50210");

        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostJsonIdempotentAsync("/api/v1/treasury/disbursements", new
        {
            cashBankAccountId = cash.Id,
            businessDate = "2026-07-05",
            amount = 3_200.00m,
            counterAccountId = utilitiesAcct.Id,
            payeeName = "BOHECO I Electric Coop",
            description = "July office electricity bill",
            cvRef = "CV-UTIL-01"
        })).StatusCode);

        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostJsonIdempotentAsync("/api/v1/treasury/disbursements", new
        {
            cashBankAccountId = cash.Id,
            businessDate = "2026-07-15",
            amount = 12_500.00m,
            counterAccountId = salariesAcct.Id,
            payeeName = "Office Staff Payroll",
            description = "Mid-month staff salaries",
            cvRef = "CV-SAL-01"
        })).StatusCode);

        // 2. High-Value Disbursement Pending Approval Queue (Cashier submits -> Branch Head approves)
        var hvReqResp = await cashierClient.PostJsonIdempotentAsync("/api/v1/treasury/disbursement-requests", new
        {
            cashBankAccountId = cash.Id,
            businessDate = "2026-07-16",
            amount = 15_000.00m,
            counterAccountId = utilitiesAcct.Id,
            payeeName = "Solar Generator Vendor",
            description = "Backup power inverter deposit",
            cvRef = "CV-HV-01"
        });
        Assert.Equal(HttpStatusCode.Created, hvReqResp.StatusCode);
        var hvReq = await hvReqResp.Content.ReadFromJsonAsync<DisbursementRequestDto>();
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostIdempotentAsync($"/api/v1/treasury/disbursement-requests/{hvReq!.Id}/approve")).StatusCode);

        // 3. Daily Physical Cash Count & Bank Reconciliation persistence + dual sign-off
        var ccResp = await cashierClient.PostAsJsonAsync("/api/v1/treasury/cash-counts", new
        {
            cashBankAccountId = cash.Id,
            businessDate = "2026-07-16",
            physicalCountedAmount = 69_300.00m,
            denominationsJson = "{\"1000\":69,\"100\":3}",
            remarks = "End of day cash count matched"
        });
        Assert.Equal(HttpStatusCode.Created, ccResp.StatusCode);
        var cc = await ccResp.Content.ReadFromJsonAsync<DailyCashCountDto>();
        Assert.Equal(0.00m, cc!.VarianceAmount);
        var ccVer = await (await bkClient.PostAsync($"/api/v1/treasury/cash-counts/{cc.Id}/verify", null)).Content.ReadFromJsonAsync<DailyCashCountDto>();
        Assert.Equal("VERIFIED", ccVer!.Status);

        var brResp = await bkClient.PostAsJsonAsync("/api/v1/treasury/bank-reconciliations", new
        {
            cashBankAccountId = bank.Id,
            statementDate = "2026-07-31",
            bankStatementBalance = 0.00m,
            depositsInTransit = 0.00m,
            outstandingChecks = 0.00m,
            notes = "July bank statement zero balance reconciled"
        });
        Assert.Equal(HttpStatusCode.Created, brResp.StatusCode);
        var br = await brResp.Content.ReadFromJsonAsync<BankReconciliationDto>();
        Assert.Equal(0.00m, br!.VarianceAmount);
        var brApp = await (await bhClient.PostAsync($"/api/v1/treasury/bank-reconciliations/{br.Id}/approve", null)).Content.ReadFromJsonAsync<BankReconciliationDto>();
        Assert.Equal("APPROVED", brApp!.Status);

        // 4. Fiscal Period Lock: close 2026-06 (dual control) -> backdated entry on 2026-06-15 MUST fail with 422 ACCOUNTING_PERIOD_CLOSED!
        var closeReqResp = await bkClient.PostAsJsonAsync("/api/v1/accounting/periods/close-request", new
        {
            periodYear = 2026,
            periodMonth = 6,
            notes = "June 2026 books closed"
        });
        Assert.Equal(HttpStatusCode.Created, closeReqResp.StatusCode);
        var period = await closeReqResp.Content.ReadFromJsonAsync<FiscalPeriodDto>();
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostAsync($"/api/v1/accounting/periods/{period!.Id}/approve", null)).StatusCode);

        var backdatedResp = await bhClient.PostJsonIdempotentAsync("/api/v1/treasury/disbursements", new
        {
            cashBankAccountId = cash.Id,
            businessDate = "2026-06-15",
            amount = 100.00m,
            counterAccountId = utilitiesAcct.Id,
            payeeName = "Backdated Vendor",
            description = "Should be blocked by closed fiscal period"
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, backdatedResp.StatusCode);
        var backdatedBody = await backdatedResp.Content.ReadAsStringAsync();
        Assert.Contains("ACCOUNTING_PERIOD_CLOSED", backdatedBody);

        // 5. CDA Statement of Financial Condition (Balance Sheet) & Statement of Operations (Income Statement) + Draft JV Inspector
        var bs = await bhClient.GetFromJsonAsync<FinancialConditionStatementDto>("/api/v1/accounting/statements/financial-condition?asOfDate=2026-07-31");
        Assert.True(bs!.IsBalanced);
        Assert.Equal(0.00m, bs.BalanceVariance);
        Assert.Equal(bs.TotalAssets, bs.TotalLiabilities + bs.TotalEquity + bs.CurrentNetSurplus);

        var ops = await bhClient.GetFromJsonAsync<OperationsStatementDto>("/api/v1/accounting/statements/operations?fromDate=2026-07-01&toDate=2026-07-31");
        Assert.Equal(30_700.00m, ops!.TotalExpenses); // 3,200 + 12,500 + 15,000
        Assert.Contains(ops.ExpenseRows, r => r.AccountCode == "50230" && r.Amount == 18_200.00m);
        Assert.Contains(ops.ExpenseRows, r => r.AccountCode == "50210" && r.Amount == 12_500.00m);

        var journals = await bhClient.GetFromJsonAsync<List<JournalEntryDto>>("/api/v1/accounting/journals?limit=10");
        var jvDetail = await bhClient.GetFromJsonAsync<JournalEntryDetailDto>($"/api/v1/accounting/journals/{journals![0].Id}");
        Assert.True(jvDetail!.Lines.Count >= 2);
        Assert.Equal(jvDetail.Lines.Sum(l => l.Debit), jvDetail.Lines.Sum(l => l.Credit));

        // 6. Enriched QuestPDF Byte Assertions via UglyToad.PdfPig (Payment Slip P/I/Pen split, Member SOA loans + ledger, RA 3765 Loan Disclosure!)
        var member = await (await bhClient.PostAsJsonAsync("/api/v1/members", new
        {
            memberCode = "DCP-PDF-01",
            firstName = "Clarissa",
            lastName = "Soriano",
            membershipType = MembershipTypes.Regular,
            membershipStatus = MembershipStatuses.Active,
            dateJoined = "2024-03-01"
        })).Content.ReadFromJsonAsync<MemberSummaryDto>();

        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostJsonIdempotentAsync("/api/v1/capital/deposits", new
        {
            memberId = member!.Id,
            accountType = CapitalAccountTypes.Cbu,
            cashBankAccountId = cash.Id,
            businessDate = "2026-07-16",
            amount = 5_000.00m,
            orRef = "OR-PDF-CBU-01"
        })).StatusCode);

        var loan = await (await bkClient.PostJsonIdempotentAsync("/api/v1/loans", new
        {
            memberId = member.Id,
            productCode = "REGULAR_LOAN",
            principalAmount = 10_000.00m,
            purpose = "Rice milling equipment",
            applicationDate = "2026-07-16",
            coMakers = new[] { "Mario Soriano" },
            collateralNotes = "Hand tractor OR/CR"
        })).Content.ReadFromJsonAsync<LoanDto>();
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostIdempotentAsync($"/api/v1/loans/{loan!.Id}/approve")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{loan.Id}/release", new
        {
            cashBankAccountId = cash.Id,
            releaseDate = "2026-07-16",
            cvRef = "CV-PDF-LN-01",
            pnRef = "PN-2026-777"
        })).StatusCode);

        var loanPay = await (await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{loan.Id}/payments", new
        {
            cashBankAccountId = cash.Id,
            businessDate = "2026-07-20",
            amount = 2_700.00m,
            orRef = "OR-PDF-LP-01"
        })).Content.ReadFromJsonAsync<LoanPaymentDto>();

        var slipBytes = await (await bhClient.PostAsJsonAsync("/api/v1/documents/payment-slip.pdf", new
        {
            sourceEventId = $"PAY-{loanPay!.Id}",
            remarks = "Loan amortization payment"
        })).Content.ReadAsByteArrayAsync();
        var slipText = ExtractPdfText(slipBytes);
        Assert.Contains("Principal Paid", slipText);
        Assert.Contains("Interest Paid", slipText);
        Assert.Contains("Remaining Loan Balance", slipText);
        Assert.True(loanPay.PrincipalAllocated > 0m);
        Assert.True(loanPay.InterestAllocated > 0m);
        Assert.Contains($"PHP {loanPay.PrincipalAllocated:N2}", slipText);
        Assert.Contains($"PHP {loanPay.InterestAllocated:N2}", slipText);
        Assert.Contains($"PHP {(10_000.00m - loanPay.PrincipalAllocated):N2}", slipText);

        var discBytes = await bhClient.GetByteArrayAsync($"/api/v1/documents/loans/{loan.Id}/disclosure.pdf");
        var discText = ExtractPdfText(discBytes);
        Assert.Contains("RA 3765", discText);
        Assert.Contains("PN-2026-777", discText);
        Assert.Contains("Monthly Interest Rate", discText);
        Assert.Contains("Mario Soriano", discText);
        Assert.Contains("Branch Head", discText);

        var soaBytes = await bhClient.GetByteArrayAsync($"/api/v1/documents/members/{member.Id}/soa.pdf");
        var soaText = ExtractPdfText(soaBytes);
        Assert.Contains("DCP-PDF-01", soaText);
        Assert.Contains(loan.LoanNo, soaText);
        Assert.Contains("Recent Share Capital (CBU) & Savings Ledger Activity", soaText);
        Assert.Contains("Overdue Arrears Summary", soaText);

        // 7. CAPR & Auditor CSV Exports: RBAC (Cashier 403 on members.csv) + RA 10173 PII audit log entry!
        Assert.Equal(HttpStatusCode.Forbidden, (await cashierClient.GetAsync("/api/v1/exports/members.csv")).StatusCode);
        var memCsvResp = await bhClient.GetAsync("/api/v1/exports/members.csv");
        Assert.Equal(HttpStatusCode.OK, memCsvResp.StatusCode);
        var memCsv = await memCsvResp.Content.ReadAsStringAsync();
        Assert.Contains("DCP-PDF-01", memCsv);

        Assert.Equal(HttpStatusCode.OK, (await bhClient.GetAsync("/api/v1/exports/loans-aging.csv")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bhClient.GetAsync("/api/v1/exports/capital-balances.csv")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bhClient.GetAsync("/api/v1/exports/trial-balance.csv?asOfDate=2026-07-31")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bhClient.GetAsync("/api/v1/exports/patronage.csv?fiscalYear=2026")).StatusCode);

        await using var conn = new NpgsqlConnection(db.MigrationConnectionString);
        await conn.OpenAsync();
        await using var piiCmd = conn.CreateCommand();
        piiCmd.CommandText = "SELECT COUNT(*) FROM audit.pii_access_logs WHERE access_scope = 'MEMBER_DIRECTORY_CSV_EXPORT';";
        Assert.True(Convert.ToInt32(await piiCmd.ExecuteScalarAsync()) >= 1);
    }

    private static string Build25ColMembersCsv(int startIndex, int endIndex)
    {
        var sb = new StringBuilder();
        sb.AppendLine("member_code,first_name,middle_name,last_name,suffix,membership_type,membership_status,date_joined,birthdate,sex,civil_status,address,municipality,province,contact_number,email,ncfrs_registered,ncfrs_number,is_coconut_farmer,is_rice_farmer,farm_area_hectares,farm_location,emergency_contact,spouse_next_of_kin,remarks");
        for (var i = startIndex; i <= endIndex; i++)
        {
            sb.AppendLine($"DCP-{i:D4},Member{i},M,Surname{i},,ASSOCIATE,ACTIVE,2024-01-15,1988-05-10,Female,Married,Purok 1,Dimiao,Bohol,0917000{i:D4},m{i}@example.local,true,RSBSA-07-{i:D5},true,false,1.25,Brgy. Poblacion,Kin {i},Spouse {i},Cut-off row {i}");
        }

        return sb.ToString();
    }

    private static string Build8ColBalancesCsv(int startIndex, int endIndex, decimal tradeArPerMember)
    {
        var sb = new StringBuilder();
        sb.AppendLine("member_code,cbu_balance,savings_balance,active_loan_no,loan_product_code,loan_remaining_principal,loan_remaining_term_months,opening_trade_ar_balance");
        for (var i = startIndex; i <= endIndex; i++)
        {
            var hasLoan = i == 1;
            var loanNo = hasLoan ? "LN-CUT-0001" : string.Empty;
            var loanPrin = hasLoan ? "5000.00" : "0.00";
            var loanTerm = hasLoan ? "4" : "0";
            sb.AppendLine($"DCP-{i:D4},1000.00,200.00,{loanNo},REGULAR_LOAN,{loanPrin},{loanTerm},{tradeArPerMember:0.00}");
        }

        return sb.ToString();
    }

    private static string ExtractPdfText(byte[] pdfBytes)
    {
        using var doc = PdfDocument.Open(pdfBytes);
        return string.Join("\n", doc.GetPages().Select(p => p.Text));
    }
}
