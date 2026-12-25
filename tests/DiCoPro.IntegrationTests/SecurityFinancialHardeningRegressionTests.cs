using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DiCoPro.BuildingBlocks;
using DiCoPro.Host.Infrastructure;
using DiCoPro.Host.Operations;
using DiCoPro.IntegrationTests.Infrastructure;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.AuditPrivacy.Contracts;
using DiCoPro.Modules.CapitalDeposits.Contracts;
using DiCoPro.Modules.Lending.Contracts;
using DiCoPro.Modules.Membership.Contracts;
using DiCoPro.Modules.PlatformTenancy.Contracts;
using DiCoPro.Modules.PlatformTenancy.Domain;
using DiCoPro.Modules.PlatformTenancy.Infrastructure;
using DiCoPro.Modules.PolicyRules.Contracts;
using DiCoPro.Modules.Treasury.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Npgsql;
using UglyToad.PdfPig;
using Xunit;

namespace DiCoPro.IntegrationTests;

[Collection("Postgres")]
public sealed class SecurityFinancialHardeningRegressionTests(DisposablePostgresFixture pg)
{
    // 1. LIVE_OPERATIONS Gate & Migration State-Machine Enforcement
    [Fact]
    public async Task OnboardingGate_BlocksLiveFinancialOps_PreventsStepSkipping_AndBlocksPostLiveImportOrBaselineSeed()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("gate");
        await using var factory = TestHostFactory.Create(db);
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var bkClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_gate",
            fullName = "Branch Head Gate",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_gate", password = "StrongPassword123!" });
        await TestHostFactory.CreateAndActivateStaffAsync(bhClient, bkClient, "bk_gate", "Bookkeeper Gate", "BookkeeperPassword123!", CooperativeRoles.Bookkeeper);

        // Seed COA & Treasury defaults (still pre-live!)
        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostAsJsonAsync("/api/v1/policies/seed-baseline", new { boardResolutionRef = "BR-2026-001" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostAsJsonAsync("/api/v1/accounting/coa/load-preset", new { presetName = CoaPresets.CdaMc202224 })).StatusCode);
        var accounts = await (await bhClient.PostAsync("/api/v1/treasury/accounts/seed-defaults", null)).Content.ReadFromJsonAsync<List<CashBankAccountDto>>();
        var cashOnHand = accounts!.Single(a => a.AccountCode == "CASH_ON_HAND");
        var member = await (await bhClient.PostAsJsonAsync("/api/v1/members", new
        {
            memberCode = "DCP-8001",
            firstName = "Lorna",
            lastName = "Reyes",
            membershipType = MembershipTypes.Regular,
            membershipStatus = MembershipStatuses.Active,
            dateJoined = "2024-01-01"
        })).Content.ReadFromJsonAsync<MemberSummaryDto>();

        // Operational financial endpoints MUST return 422 ONBOARDING_NOT_LIVE before Opening Balance Lock!
        var recBlocked = await bhClient.PostJsonIdempotentAsync("/api/v1/treasury/receipts", new
        {
            cashBankAccountId = cashOnHand.Id,
            businessDate = "2026-07-01",
            amount = 500m,
            creditSystemRole = SystemAccountRoles.OtherOperatingIncome,
            counterpartyName = "Premature Receipt",
            description = "Must fail"
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, recBlocked.StatusCode);
        Assert.Contains("ONBOARDING_NOT_LIVE", await recBlocked.Content.ReadAsStringAsync());

        var depBlocked = await bhClient.PostJsonIdempotentAsync("/api/v1/capital/deposits", new
        {
            memberId = member!.Id,
            accountType = CapitalAccountTypes.Cbu,
            cashBankAccountId = cashOnHand.Id,
            businessDate = "2026-07-01",
            amount = 500m,
            orRef = "OR-PRE-LIVE"
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, depBlocked.StatusCode);

        var loanBlocked = await bhClient.PostJsonIdempotentAsync("/api/v1/loans", new
        {
            memberId = member.Id,
            productCode = "REGULAR_LOAN",
            principalAmount = 5000m,
            purpose = "Premature Loan",
            applicationDate = "2026-07-01"
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, loanBlocked.StatusCode);

        var jvBlocked = await bkClient.PostJsonIdempotentAsync("/api/v1/accounting/journals/manual", new
        {
            businessDate = "2026-07-01",
            description = "Premature JV",
            lines = new[]
            {
                new { accountId = (Guid?)null, systemRole = SystemAccountRoles.OfficeAdminExpense, debit = 100m, credit = 0m },
                new { accountId = (Guid?)null, systemRole = SystemAccountRoles.AccountsPayable, debit = 0m, credit = 100m }
            }
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, jvBlocked.StatusCode);

        // Lock Opening Balances CANNOT skip Pilot & Cut-Off from pre-pilot state (422)
        var prematureLock = await bhClient.PostAsJsonAsync("/api/v1/migration/lock-opening-balances", new
        {
            boardResolutionRef = "BR-PREMATURE",
            remarks = "Attempting to bypass pilot"
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, prematureLock.StatusCode);

        // Complete valid onboarding sequence -> LIVE_OPERATIONS
        var pilotCsv = BuildPilotMembersCsv(10);
        Assert.Equal(HttpStatusCode.Created, (await bkClient.PostAsJsonAsync("/api/v1/migration/pilot-import", new { cutOffDate = "2026-01-01", membersCsv = pilotCsv, openingBalancesCsv = "", cashBankCsv = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostAsJsonAsync("/api/v1/migration/pilot-signoff", new { notes = "Verified" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await bkClient.PostAsJsonAsync("/api/v1/migration/cutoff-import", new { cutOffDate = "2026-01-01", membersCsv = "", openingBalancesCsv = "", cashBankCsv = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostAsJsonAsync("/api/v1/migration/lock-opening-balances", new { boardResolutionRef = "BR-LOCK-001", remarks = "Go live" })).StatusCode);

        // Post-live: pilot-import AND seed-baseline MUST be permanently rejected (422)!
        var postLivePilot = await bkClient.PostAsJsonAsync("/api/v1/migration/pilot-import", new { cutOffDate = "2026-07-01", membersCsv = pilotCsv, openingBalancesCsv = "", cashBankCsv = "" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, postLivePilot.StatusCode);

        var postLiveBaseline = await bhClient.PostAsJsonAsync("/api/v1/policies/seed-baseline", new { boardResolutionRef = "BR-POST-LIVE" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, postLiveBaseline.StatusCode);
    }

    // 2. Fail-Closed Unauthenticated LAN Protection + Role Gates + Subledger GL Reversal Block
    [Fact]
    public async Task FailClosedAuth_BlocksUnauthenticatedFinancialAndOfficeEndpoints_AndEnforcesRoleAndSubledgerReversalGates()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("unauth");
        await using var factory = TestHostFactory.Create(db);
        using var anonClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var cashierClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_authgate",
            fullName = "Branch Head",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_authgate", password = "StrongPassword123!" });
        await TestHostFactory.CreateAndActivateStaffAsync(bhClient, cashierClient, "cashier_authgate", "Cashier", "CashierPassword123!", CooperativeRoles.Cashier);

        var accounts = await TestHostFactory.CompleteOnboardingToLiveAsync(bhClient);
        var cashOnHand = accounts.Single(a => a.AccountCode == "CASH_ON_HAND");

        // Post a Treasury receipt so we have an automated subledger journal entry in accounting.journal_entries
        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostJsonIdempotentAsync("/api/v1/treasury/receipts", new
        {
            cashBankAccountId = cashOnHand.Id,
            businessDate = "2026-07-01",
            amount = 2_000.00m,
            creditSystemRole = SystemAccountRoles.OtherOperatingIncome,
            counterpartyName = "Member Fee",
            description = "Annual fee"
        })).StatusCode);

        // Unauthenticated LAN requests MUST receive 401 Unauthorized across ALL protected endpoints
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync("/api/v1/accounting/trial-balance")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync("/api/v1/accounting/parity")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync($"/api/v1/loans/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync("/api/v1/platform/office")).StatusCode);

        // Public health & auth status remain reachable
        Assert.Equal(HttpStatusCode.OK, (await anonClient.GetAsync("/api/v1/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonClient.GetAsync("/api/v1/auth/status")).StatusCode);

        // Cashier denied access to Trial Balance & Parity reports (403 Forbidden)
        Assert.Equal(HttpStatusCode.Forbidden, (await cashierClient.GetAsync("/api/v1/accounting/trial-balance")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await cashierClient.GetAsync("/api/v1/accounting/parity")).StatusCode);

        // Raw GL reversal of an automated Treasury subledger journal MUST be blocked (422 SUBLEDGER_REVERSAL_BLOCKED)
        var journals = await bhClient.GetFromJsonAsync<List<JournalEntryDto>>("/api/v1/accounting/journals?limit=20");
        var treasuryJv = journals!.First(j => j.SourceModule == "Treasury");
        var rawRevResp = await bhClient.PostJsonIdempotentAsync($"/api/v1/accounting/journals/{treasuryJv.Id}/reverse", new { reason = "Attempt raw GL reversal" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rawRevResp.StatusCode);
        Assert.Contains("SUBLEDGER_REVERSAL_BLOCKED", await rawRevResp.Content.ReadAsStringAsync());
    }

    // 3. DRAFT GL Line Exclusion in Parity Report + Draft-Blocking on Opening Balance Lock
    [Fact]
    public async Task DraftJournals_AreExcludedFromGlParity_AndBlockOpeningBalanceLockUntilPosted()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("draftgl");
        await using var factory = TestHostFactory.Create(db);
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var bkClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_draft",
            fullName = "Branch Head",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_draft", password = "StrongPassword123!" });
        await TestHostFactory.CreateAndActivateStaffAsync(bhClient, bkClient, "bk_draft", "Bookkeeper", "BookkeeperPassword123!", CooperativeRoles.Bookkeeper);

        var accounts = await TestHostFactory.CompleteOnboardingToLiveAsync(bhClient, bkClient);
        var cashOnHand = accounts.Single(a => a.AccountCode == "CASH_ON_HAND");

        // Enable StageOperationalJournalsAsDraft = true
        var toggleDraft = await bkClient.PostAsJsonAsync("/api/v1/policies/", new
        {
            policyDomain = PolicyDomains.OperatingToggles,
            policyKey = "DEFAULT",
            effectiveFrom = "2026-01-01",
            boardResolutionRef = "BR-DRAFT-MODE",
            payload = new OperatingTogglesPayload(
                StageOperationalJournalsAsDraft: true,
                IncludeLoanInterestInPatronage: true,
                RequireManualPenaltyReview: true)
        });
        Assert.Equal(HttpStatusCode.Created, toggleDraft.StatusCode);
        var toggleId = (await toggleDraft.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostAsync($"/api/v1/policies/{toggleId}/approve", null)).StatusCode);

        var member = await (await bhClient.PostAsJsonAsync("/api/v1/members", new
        {
            memberCode = "DCP-8101",
            firstName = "Cesar",
            lastName = "Diaz",
            membershipType = MembershipTypes.Regular,
            membershipStatus = MembershipStatuses.Active,
            dateJoined = "2024-03-01"
        })).Content.ReadFromJsonAsync<MemberSummaryDto>();

        // Post ₱2,500 CBU deposit while StageOperationalJournalsAsDraft == true
        var depResp = await bhClient.PostJsonIdempotentAsync("/api/v1/capital/deposits", new
        {
            memberId = member!.Id,
            accountType = CapitalAccountTypes.Cbu,
            cashBankAccountId = cashOnHand.Id,
            businessDate = "2026-07-05",
            amount = 2_500.00m,
            orRef = "OR-DRAFT-001"
        });
        Assert.Equal(HttpStatusCode.Created, depResp.StatusCode);

        // Parity MUST report GlBalance == 0.00 (NOT counting unposted DRAFT lines!) while SubledgerBalance == 2,500.00
        var parityBeforePost = await bhClient.GetFromJsonAsync<FullParityReportDto>("/api/v1/accounting/parity");
        var cbuCheckBefore = parityBeforePost!.Checks.Single(c => c.SystemAccountRole == SystemAccountRoles.MembersShareCapital);
        Assert.Equal(2_500.00m, cbuCheckBefore.SubledgerBalance);
        Assert.Equal(0.00m, cbuCheckBefore.GlBalance);
        Assert.False(cbuCheckBefore.IsReconciled);

        var tbBefore = await bhClient.GetFromJsonAsync<TrialBalanceReportDto>("/api/v1/accounting/trial-balance");
        Assert.True(tbBefore!.DraftJournalCount >= 1);

        // Post the staged DRAFT journal entry -> GL Parity immediately reconciles to 0.00 variance!
        var journals = await bhClient.GetFromJsonAsync<List<JournalEntryDto>>("/api/v1/accounting/journals?limit=10");
        var draftJv = journals!.First(j => j.Status == "DRAFT");
        Assert.Equal(HttpStatusCode.OK, (await bkClient.PostIdempotentAsync($"/api/v1/accounting/journals/{draftJv.Id}/post")).StatusCode);

        var parityAfterPost = await bhClient.GetFromJsonAsync<FullParityReportDto>("/api/v1/accounting/parity");
        var cbuCheckAfter = parityAfterPost!.Checks.Single(c => c.SystemAccountRole == SystemAccountRoles.MembersShareCapital);
        Assert.Equal(2_500.00m, cbuCheckAfter.GlBalance);
        Assert.Equal(0.00m, cbuCheckAfter.Variance);
        Assert.True(parityAfterPost.AllSubledgersReconciled);

        // Also prove LockOpeningBalancesAsync rejects open DRAFT journals (422 UNPOSTED_DRAFTS_EXIST)
        var draftLockDb = await pg.CreateIsolatedDatabaseAsync("draftlock");
        await using var lockFactory = TestHostFactory.Create(draftLockDb);
        using var lockBh = lockFactory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var lockBk = lockFactory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await lockBh.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new { username = "bh_dlock", fullName = "BH", password = "StrongPassword123!", role = CooperativeRoles.BranchHead });
        await lockBh.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_dlock", password = "StrongPassword123!" });
        await TestHostFactory.CreateAndActivateStaffAsync(lockBh, lockBk, "bk_dlock", "BK", "BookkeeperPassword123!", CooperativeRoles.Bookkeeper);
        Assert.Equal(HttpStatusCode.Created, (await lockBh.PostAsJsonAsync("/api/v1/policies/seed-baseline", new { boardResolutionRef = "BR-DL-1" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await lockBh.PostAsJsonAsync("/api/v1/accounting/coa/load-preset", new { presetName = CoaPresets.CdaMc202224 })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await lockBh.PostAsync("/api/v1/treasury/accounts/seed-defaults", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await lockBk.PostAsJsonAsync("/api/v1/migration/pilot-import", new { cutOffDate = "2026-01-01", membersCsv = BuildPilotMembersCsv(10), openingBalancesCsv = "", cashBankCsv = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lockBh.PostAsJsonAsync("/api/v1/migration/pilot-signoff", new { notes = "ok" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await lockBk.PostAsJsonAsync("/api/v1/migration/cutoff-import", new { cutOffDate = "2026-01-01", membersCsv = "", openingBalancesCsv = "", cashBankCsv = "" })).StatusCode);

        // Insert a DRAFT journal directly into accounting.journal_entries and verify LockOpeningBalances rejects it (422)
        await using (var conn = new NpgsqlConnection(draftLockDb.AppConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO accounting.journal_entries (id, voucher_no, business_date, description, source_module, source_event_type, source_event_id, status, prepared_by_user_id, recorded_at_utc)
                SELECT @id, 'JV-DRAFT-BLOCK-01', DATE '2026-01-01', 'Unposted draft before lock', 'AccountingGl', 'MANUAL_JOURNAL', 'DRAFT-LOCK-1', 'DRAFT',
                       (SELECT id FROM platform.staff_users WHERE username = 'bk_dlock' LIMIT 1), NOW();
                """;
            cmd.Parameters.AddWithValue("id", Guid.NewGuid());
            await cmd.ExecuteNonQueryAsync();
        }

        var lockBlockedByDraft = await lockBh.PostAsJsonAsync("/api/v1/migration/lock-opening-balances", new { boardResolutionRef = "BR-DL-LOCK", remarks = "Should reject draft" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, lockBlockedByDraft.StatusCode);
        Assert.Contains("UNPOSTED_DRAFTS_EXIST", await lockBlockedByDraft.Content.ReadAsStringAsync());
    }

    // 4. Full 8+ Field RA 10173 PII Masking + Audit Logging on Reveal & PDF Exports
    [Fact]
    public async Task MemberProfile_MasksAllEightSensitivePiiFieldsByDefault_AndAuditLogsAuthorizedRevealAndPdfExports()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("piimask");
        await using var factory = TestHostFactory.Create(db);
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var cashierClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_pii",
            fullName = "Branch Head",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_pii", password = "StrongPassword123!" });
        await TestHostFactory.CreateAndActivateStaffAsync(bhClient, cashierClient, "cashier_pii", "Cashier", "CashierPassword123!", CooperativeRoles.Cashier);

        await TestHostFactory.CompleteOnboardingToLiveAsync(bhClient);

        var created = await (await bhClient.PostAsJsonAsync("/api/v1/members", new
        {
            memberCode = "DCP-8201",
            firstName = "Marites",
            middleName = "Santos",
            lastName = "Calderon",
            membershipType = MembershipTypes.Regular,
            membershipStatus = MembershipStatuses.Active,
            dateJoined = "2024-02-15",
            birthdate = "1982-09-14",
            address = "Purok 3, Poblacion, Dimiao, Bohol",
            municipality = "Dimiao",
            province = "Bohol",
            contactNumber = "09171234567",
            email = "marites.calderon@example.ph",
            emergencyContact = "Roberto Calderon",
            emergencyContactNo = "09189876543",
            spouseNextOfKin = "Roberto Calderon",
            ncfrsRegistered = true,
            ncfrsNumber = "NCFRS-07-1234-5678",
            isCoconutFarmer = true,
            isRiceFarmer = false,
            farmAreaHectares = 2.5m,
            farmLocation = "Barangay Balbalan, Dimiao"
        })).Content.ReadFromJsonAsync<MemberSummaryDto>();

        // Default GET by Cashier MUST mask ALL sensitive RA 10173 fields!
        var masked = await cashierClient.GetFromJsonAsync<MemberProfileDto>($"/api/v1/members/{created!.Id}");
        Assert.NotNull(masked);
        Assert.False(masked!.PiiUnmasked);
        Assert.Null(masked.Birthdate);
        Assert.DoesNotContain("Purok 3", masked.Address ?? "");
        Assert.DoesNotContain("1234567", masked.ContactNumber ?? "");
        Assert.DoesNotContain("marites.calderon", masked.Email ?? "");
        Assert.DoesNotContain("1234-5678", masked.NcfrsNumber ?? "");
        Assert.DoesNotContain("Balbalan", masked.FarmLocation ?? "");
        Assert.DoesNotContain("Roberto", masked.EmergencyContact ?? "");
        Assert.DoesNotContain("9876543", masked.EmergencyContactNo ?? "");
        Assert.DoesNotContain("Roberto", masked.SpouseNextOfKin ?? "");

        // Wrong password rejected (401); password-confirmed POST /reveal-pii returns all fields unmasked AND writes audit.pii_access_logs
        var badPwdReveal = await bhClient.PostAsJsonAsync($"/api/v1/members/{created.Id}/reveal-pii", new
        {
            reason = "Annual CDA member registry verification",
            password = "WrongPassword123!"
        });
        Assert.Equal(HttpStatusCode.Unauthorized, badPwdReveal.StatusCode);

        var revealResp = await bhClient.PostAsJsonAsync($"/api/v1/members/{created.Id}/reveal-pii", new
        {
            reason = "Annual CDA member registry verification",
            password = "StrongPassword123!"
        });
        Assert.Equal(HttpStatusCode.OK, revealResp.StatusCode);
        var unmasked = await revealResp.Content.ReadFromJsonAsync<MemberProfileDto>();
        Assert.True(unmasked!.PiiUnmasked);
        Assert.Equal(new DateOnly(1982, 9, 14), unmasked.Birthdate);
        Assert.Equal("Purok 3, Poblacion, Dimiao, Bohol", unmasked.Address);
        Assert.Equal("09171234567", unmasked.ContactNumber);
        Assert.Equal("marites.calderon@example.ph", unmasked.Email);
        Assert.Equal("NCFRS-07-1234-5678", unmasked.NcfrsNumber);
        Assert.Equal("Barangay Balbalan, Dimiao", unmasked.FarmLocation);
        Assert.Equal("Roberto Calderon", unmasked.EmergencyContact);
        Assert.Equal("09189876543", unmasked.EmergencyContactNo);
        Assert.Equal("Roberto Calderon", unmasked.SpouseNextOfKin);

        // SOA PDF export also records audit.pii_access_logs
        var soaResp = await bhClient.GetAsync($"/api/v1/documents/members/{created.Id}/soa.pdf");
        Assert.Equal(HttpStatusCode.OK, soaResp.StatusCode);

        var piiLogs = await bhClient.GetFromJsonAsync<List<PiiAccessLogRecord>>("/api/v1/audit/pii-access?limit=20");
        Assert.NotNull(piiLogs);
        Assert.Contains(piiLogs!, l => l.MemberId == created.Id && l.Reason.Contains("CDA member registry", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(piiLogs!, l => l.MemberId == created.Id && l.AccessScope.Contains("SOA", StringComparison.OrdinalIgnoreCase));
    }

    // 5. Concurrent Atomic Idempotency-Key Race + Mandatory Header + Binary PDF Replay Safety
    [Fact]
    public async Task ConcurrentIdenticalIdempotencyKey_PostsExactlyOnce_AndBinaryPdfEndpointReplaysWithoutJsonError()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("idem");
        await using var factory = TestHostFactory.Create(db);
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_idem",
            fullName = "Branch Head",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_idem", password = "StrongPassword123!" });

        var accounts = await TestHostFactory.CompleteOnboardingToLiveAsync(bhClient);
        var cashOnHand = accounts.Single(a => a.AccountCode == "CASH_ON_HAND");

        var member = await (await bhClient.PostAsJsonAsync("/api/v1/members", new
        {
            memberCode = "DCP-8301",
            firstName = "Nestor",
            lastName = "Aquino",
            membershipType = MembershipTypes.Regular,
            membershipStatus = MembershipStatuses.Active,
            dateJoined = "2024-01-01"
        })).Content.ReadFromJsonAsync<MemberSummaryDto>();

        // Missing Idempotency-Key on financial mutation MUST fail 400 IDEMPOTENCY_KEY_REQUIRED
        var noKeyResp = await bhClient.PostAsJsonAsync("/api/v1/capital/deposits", new
        {
            memberId = member!.Id,
            accountType = CapitalAccountTypes.Cbu,
            cashBankAccountId = cashOnHand.Id,
            businessDate = "2026-07-05",
            amount = 1_000.00m,
            orRef = "OR-NO-KEY"
        });
        Assert.Equal(HttpStatusCode.BadRequest, noKeyResp.StatusCode);
        Assert.Contains("IDEMPOTENCY_KEY_REQUIRED", await noKeyResp.Content.ReadAsStringAsync());

        // 5 concurrent identical requests with the SAME Idempotency-Key MUST post money EXACTLY ONCE!
        var sharedKey = Guid.NewGuid().ToString();
        var payload = new
        {
            memberId = member.Id,
            accountType = CapitalAccountTypes.Cbu,
            cashBankAccountId = cashOnHand.Id,
            businessDate = "2026-07-05",
            amount = 1_000.00m,
            orRef = "OR-RACE-001"
        };

        var raceTasks = Enumerable.Range(0, 5)
            .Select(_ => bhClient.PostJsonIdempotentAsync("/api/v1/capital/deposits", payload, sharedKey))
            .ToArray();
        var raceResponses = await Task.WhenAll(raceTasks);

        Assert.Contains(raceResponses, r => r.StatusCode == HttpStatusCode.Created && !r.Headers.Contains("X-Idempotent-Replay"));
        Assert.All(raceResponses, r =>
            Assert.True(
                r.StatusCode == HttpStatusCode.Created || r.StatusCode == HttpStatusCode.Conflict,
                $"Expected 201 Created or 409 In-Progress/Replay, got {(int)r.StatusCode}"));

        // Verify CBU subledger increased EXACTLY ONCE (₱1,000.00, NOT ₱5,000.00)
        var capAccts = await bhClient.GetFromJsonAsync<List<CapitalAccountDto>>($"/api/v1/capital/members/{member.Id}/accounts");
        Assert.Equal(1_000.00m, capAccts!.Single(a => a.AccountType == CapitalAccountTypes.Cbu).CurrentBalance);

        // Binary PDF endpoint WITH Idempotency-Key must succeed (200) and replay identical PDF bytes without PG 22P02 JSONB crash!
        var capTxs = await bhClient.GetFromJsonAsync<List<CapitalLedgerEntryDto>>($"/api/v1/capital/members/{member.Id}/ledger");
        var depTx = capTxs!.First();
        var pdfKey = Guid.NewGuid().ToString();
        var pdfBody = new { sourceEventId = depTx.SourceEventId, remarks = "Idempotent PDF test" };

        var pdfResp1 = await bhClient.PostJsonIdempotentAsync("/api/v1/documents/payment-slip.pdf", pdfBody, pdfKey);
        Assert.Equal(HttpStatusCode.OK, pdfResp1.StatusCode);
        var pdfBytes1 = await pdfResp1.Content.ReadAsByteArrayAsync();
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdfBytes1, 0, 5));

        var pdfResp2 = await bhClient.PostJsonIdempotentAsync("/api/v1/documents/payment-slip.pdf", pdfBody, pdfKey);
        Assert.Equal(HttpStatusCode.OK, pdfResp2.StatusCode);
        Assert.True(pdfResp2.Headers.Contains("X-Idempotent-Replay"));
        var pdfBytes2 = await pdfResp2.Content.ReadAsByteArrayAsync();
        Assert.Equal(pdfBytes1, pdfBytes2);
    }

    // 6. Future Policy Preservation, Diminishing CBU Retention + PDF, Serial Dedup, Treasury Control Guard, Fail-Closed Backups, Offline TOTP MFA, & Dev CLI
    [Fact]
    public async Task FinancialGuards_FuturePolicy_DiminishingCbuPdf_SerialDedup_TreasuryControl_FailClosedBackups_TotpMfa_And_DevCli()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("guards");
        var backupDir = Path.Combine(Path.GetTempPath(), $"dicopro-guards-bkp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(backupDir);

        try
        {
            await using var factory = TestHostFactory.Create(db, backupDir: backupDir, backupKeyBase64: TestHostFactory.TestBackupKeyBase64);
            using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
            using var bkClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
            using var loClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
            using var cashierClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

            await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
            {
                username = "bh_guards",
                fullName = "Branch Head",
                password = "StrongPassword123!",
                role = CooperativeRoles.BranchHead
            });
            await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_guards", password = "StrongPassword123!" });

            await TestHostFactory.CreateAndActivateStaffAsync(bhClient, bkClient, "bk_guards", "Bookkeeper", "BookkeeperPassword123!", CooperativeRoles.Bookkeeper);
            await TestHostFactory.CreateAndActivateStaffAsync(bhClient, loClient, "lo_guards", "Loan Officer", "LoanOfficerPassword123!", CooperativeRoles.LoanOfficer);
            await TestHostFactory.CreateAndActivateStaffAsync(bhClient, cashierClient, "cashier_guards", "Cashier", "CashierPassword123!", CooperativeRoles.Cashier);

            var accounts = await TestHostFactory.CompleteOnboardingToLiveAsync(bhClient, bkClient);
            var cashOnHand = accounts.Single(a => a.AccountCode == "CASH_ON_HAND");

            // Seed ₱100,000 vault cash
            Assert.Equal(HttpStatusCode.Created, (await bhClient.PostJsonIdempotentAsync("/api/v1/treasury/receipts", new
            {
                cashBankAccountId = cashOnHand.Id,
                businessDate = "2026-07-01",
                amount = 100_000.00m,
                creditSystemRole = SystemAccountRoles.ReservesUndividedSurplus,
                counterpartyName = "Seed Vault",
                description = "Initial cash",
                orRef = "OR-SHARED-DUP-001"
            })).StatusCode);

            // 6a. Standalone Treasury receipt CANNOT credit protected subledger control accounts (LOANS_RECEIVABLE / MEMBERS_SHARE_CAPITAL)
            var badControlRole = await bhClient.PostJsonIdempotentAsync("/api/v1/treasury/receipts", new
            {
                cashBankAccountId = cashOnHand.Id,
                businessDate = "2026-07-01",
                amount = 500.00m,
                creditSystemRole = SystemAccountRoles.LoansReceivable,
                counterpartyName = "Bypass Attempt",
                description = "Should fail"
            });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, badControlRole.StatusCode);

            // 6b. Cashier high-value disbursement >= ₱25,000 blocked (403)
            var highValDisb = await cashierClient.PostJsonIdempotentAsync("/api/v1/treasury/disbursements", new
            {
                cashBankAccountId = cashOnHand.Id,
                businessDate = "2026-07-01",
                amount = 30_000.00m,
                debitSystemRole = SystemAccountRoles.OfficeAdminExpense,
                counterpartyName = "Big Supplier",
                description = "Exceeds threshold",
                cvRef = "CV-HIGHVAL-001"
            });
            Assert.Equal(HttpStatusCode.Forbidden, highValDisb.StatusCode);

            // 6c. Future-dated policy approval preserves currently active v1 for today's loans!
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var futureDate = today.AddDays(30);
            var futurePolicyResp = await bkClient.PostAsJsonAsync("/api/v1/policies/", new
            {
                policyDomain = PolicyDomains.LoanProduct,
                policyKey = "REGULAR_LOAN",
                effectiveFrom = futureDate.ToString("yyyy-MM-dd"),
                boardResolutionRef = "BR-2026-FUTURE",
                payload = new LoanProductPolicyPayload(
                    "REGULAR_LOAN", "Regular Member Loan Future Rate", InterestMethods.FlatAddOn,
                    0.04m, 6, 0.03m, 0.005m, 0.00m, 0.01m, 0.03m, 0.02m, 3, 2,
                    ["Penalty", "Interest", "Principal", "Other"])
            });
            Assert.Equal(HttpStatusCode.Created, futurePolicyResp.StatusCode);
            var futurePolicyId = (await futurePolicyResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.OK, (await bhClient.PostAsync($"/api/v1/policies/{futurePolicyId}/approve", null)).StatusCode);

            var member = await (await bhClient.PostAsJsonAsync("/api/v1/members", new
            {
                memberCode = "DCP-8401",
                firstName = "Teresita",
                lastName = "Nunez",
                membershipType = MembershipTypes.Regular,
                membershipStatus = MembershipStatuses.Active,
                dateJoined = "2024-01-01"
            })).Content.ReadFromJsonAsync<MemberSummaryDto>();

            // Originate REGULAR_LOAN today -> MUST still resolve active v1 (0.02m), NOT 404 or future 0.04m!
            var todayLoanResp = await loClient.PostJsonIdempotentAsync("/api/v1/loans", new
            {
                memberId = member!.Id,
                productCode = "REGULAR_LOAN",
                principalAmount = 10_000.00m,
                purpose = "Future policy preservation check",
                applicationDate = today.ToString("yyyy-MM-dd")
            });
            Assert.Equal(HttpStatusCode.Created, todayLoanResp.StatusCode);
            var todayLoan = await todayLoanResp.Content.ReadFromJsonAsync<LoanDto>();
            Assert.Equal(0.02m, todayLoan!.MonthlyInterestRate);

            // 6d. DIMINISHING_LOAN with CbuRetentionRate = 0.01 (1%) -> release credits BOTH Savings (+₱50) & CBU (+₱100) + Loan Disclosure PDF renders CBU Retention!
            var dimDraft = await bkClient.PostAsJsonAsync("/api/v1/policies/", new
            {
                policyDomain = PolicyDomains.LoanProduct,
                policyKey = "DIMINISHING_CBU",
                effectiveFrom = "2026-01-01",
                boardResolutionRef = "BR-2026-DIM",
                payload = new LoanProductPolicyPayload(
                    "DIMINISHING_CBU", "Diminishing Loan with CBU Build-Up", InterestMethods.DiminishingBalance,
                    0.015m, 12, 0.03m, 0.005m, 0.01m, 0.01m, 0.03m, 0.02m, 3, 2,
                    ["Penalty", "Interest", "Principal", "Other"])
            });
            Assert.Equal(HttpStatusCode.Created, dimDraft.StatusCode);
            var dimId = (await dimDraft.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.OK, (await bhClient.PostAsync($"/api/v1/policies/{dimId}/approve", null)).StatusCode);

            var dimLoan = await (await loClient.PostJsonIdempotentAsync("/api/v1/loans", new
            {
                memberId = member.Id,
                productCode = "DIMINISHING_CBU",
                principalAmount = 10_000.00m,
                purpose = "Agri equipment",
                applicationDate = "2026-07-01"
            })).Content.ReadFromJsonAsync<LoanDto>();
            Assert.Equal(HttpStatusCode.OK, (await bhClient.PostIdempotentAsync($"/api/v1/loans/{dimLoan!.Id}/approve")).StatusCode);
            var dimReleased = await (await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{dimLoan.Id}/release", new
            {
                cashBankAccountId = cashOnHand.Id,
                releaseDate = "2026-07-01",
                cvRef = "CV-DIM-001"
            })).Content.ReadFromJsonAsync<LoanDto>();

            Assert.Equal(300.00m, dimReleased!.ServiceChargeAmount);
            Assert.Equal(50.00m, dimReleased.SavingsRetentionAmount);
            Assert.Equal(100.00m, dimReleased.CbuRetentionAmount);
            Assert.Equal(9_550.00m, dimReleased.NetProceedsAmount);

            var dimPdfBytes = await bhClient.GetByteArrayAsync($"/api/v1/documents/loans/{dimReleased.Id}/disclosure.pdf");
            using (var pdf = PdfDocument.Open(dimPdfBytes))
            {
                var text = string.Join("\n", pdf.GetPages().Select(p => p.Text)).Normalize(NormalizationForm.FormKC);
                Assert.Contains("CBU Retention: PHP 100.00", text);
                Assert.Contains("Net Proceeds: PHP 9,550.00", text);
            }

            // 6e. Duplicate physical BIR_OR & CV serials rejected (409) across CapitalDeposits and Lending!
            var dupCapOr = await bhClient.PostJsonIdempotentAsync("/api/v1/capital/deposits", new
            {
                memberId = member.Id,
                accountType = CapitalAccountTypes.Cbu,
                cashBankAccountId = cashOnHand.Id,
                businessDate = "2026-07-02",
                amount = 500.00m,
                orRef = "OR-SHARED-DUP-001" // already used in Treasury receipt!
            });
            Assert.Equal(HttpStatusCode.Conflict, dupCapOr.StatusCode);

            var dupLoanOr = await bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{dimReleased.Id}/payments", new
            {
                cashBankAccountId = cashOnHand.Id,
                businessDate = "2026-08-01",
                amount = 900.00m,
                orRef = "OR-SHARED-DUP-001"
            });
            Assert.Equal(HttpStatusCode.Conflict, dupLoanOr.StatusCode);

            var parity = await bhClient.GetFromJsonAsync<FullParityReportDto>("/api/v1/accounting/parity");
            Assert.True(parity!.TrialBalanceBalanced);
            Assert.True(parity.AllSubledgersReconciled);

            // 6f. Backup path traversal rejected (422)
            var traversalResp = await bhClient.PostAsJsonAsync("/api/v1/ops/backups/verify", new
            {
                backupFileName = "../evil.dcbackup"
            });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, traversalResp.StatusCode);

            // 6g. Offline Google Authenticator RFC 6238 TOTP MFA full flow (setup -> verify -> login challenge -> replay block -> recovery code)
            var mfaSetupResp = await bhClient.PostAsJsonAsync("/api/v1/auth/mfa/setup", new { currentPassword = "StrongPassword123!" });
            Assert.Equal(HttpStatusCode.OK, mfaSetupResp.StatusCode);
            var mfaSetup = await mfaSetupResp.Content.ReadFromJsonAsync<MfaSetupResult>();
            Assert.NotNull(mfaSetup);
            Assert.StartsWith("otpauth://totp/", mfaSetup!.OtpAuthUri);
            Assert.Equal(8, mfaSetup.RecoveryCodes.Count);

            var enrollmentCode = TotpAuthenticator.ComputeCode(mfaSetup.SecretBase32, DateTimeOffset.UtcNow);
            var mfaVerifyResp = await bhClient.PostAsJsonAsync("/api/v1/auth/mfa/verify", new { totpCode = enrollmentCode });
            Assert.Equal(HttpStatusCode.NoContent, mfaVerifyResp.StatusCode);

            // Login without TOTP code MUST fail with 401 MFA_REQUIRED
            using var mfaLoginClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
            var challengeResp = await mfaLoginClient.PostAsJsonAsync("/api/v1/auth/login", new
            {
                username = "bh_guards",
                password = "StrongPassword123!"
            });
            Assert.Equal(HttpStatusCode.Unauthorized, challengeResp.StatusCode);
            Assert.Contains("MFA_REQUIRED", await challengeResp.Content.ReadAsStringAsync());

            // Replaying the exact same enrollment code in the same 30s step MUST fail (401)!
            var replayCodeResp = await mfaLoginClient.PostAsJsonAsync("/api/v1/auth/login", new
            {
                username = "bh_guards",
                password = "StrongPassword123!",
                totpCode = enrollmentCode
            });
            Assert.Equal(HttpStatusCode.Unauthorized, replayCodeResp.StatusCode);

            // Single-use recovery code succeeds ONCE (200 OK) and fails on second attempt (401)
            var firstRecovery = mfaSetup.RecoveryCodes[0];
            var recoveryOk = await mfaLoginClient.PostAsJsonAsync("/api/v1/auth/login", new
            {
                username = "bh_guards",
                password = "StrongPassword123!",
                recoveryCode = firstRecovery
            });
            Assert.Equal(HttpStatusCode.OK, recoveryOk.StatusCode);

            using var mfaReplayClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
            var recoveryReuse = await mfaReplayClient.PostAsJsonAsync("/api/v1/auth/login", new
            {
                username = "bh_guards",
                password = "StrongPassword123!",
                recoveryCode = firstRecovery
            });
            Assert.Equal(HttpStatusCode.Unauthorized, recoveryReuse.StatusCode);
        }
        finally
        {
            if (Directory.Exists(backupDir))
            {
                Directory.Delete(backupDir, recursive: true);
            }
        }

        // 6h. Fail-closed backup when DICOPRO_BACKUP_KEY_BASE64 is missing!
        var noKeyDb = await pg.CreateIsolatedDatabaseAsync("nokeybkp");
        await using (var noKeyFactory = TestHostFactory.Create(noKeyDb, backupKeyBase64: ""))
        {
            using var adminClient = noKeyFactory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
            await adminClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
            {
                username = "bh_nokey",
                fullName = "Branch Head",
                password = "StrongPassword123!",
                role = CooperativeRoles.BranchHead
            });
            await adminClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_nokey", password = "StrongPassword123!" });

            var failClosedResp = await adminClient.PostAsync("/api/v1/ops/backups/run", null);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, failClosedResp.StatusCode);
            Assert.Contains("BACKUP_KEY_MISSING", await failClosedResp.Content.ReadAsStringAsync());
        }

        // 6i. Dev CLI Tools: --dev-seed --live works in Development and is strictly blocked in Production (exit 2)
        var devCliDb = await pg.CreateIsolatedDatabaseAsync("devcli");
        await using (var devFactory = TestHostFactory.Create(devCliDb))
        {
            _ = devFactory.CreateClient(); // trigger migrations & host startup
            var installers = devFactory.Services.GetServices<IModuleInstaller>().ToList();
            var pgOptions = new PostgresConnectionOptions
            {
                MigrationConnectionString = devCliDb.MigrationConnectionString,
                AppConnectionString = devCliDb.AppConnectionString,
                AppRoleName = devCliDb.AppRoleName
            };

            var prodEnv = new FakeHostEnvironment("Production");
            var blockedCode = await DevCliCommands.ExecuteAsync(["--dev-seed", "--live", "--members", "12"], devFactory.Services, prodEnv, installers, pgOptions);
            Assert.Equal(2, blockedCode);

            var devEnv = new FakeHostEnvironment("Development");
            var seedCode = await DevCliCommands.ExecuteAsync(["--dev-seed", "--live", "--members", "12"], devFactory.Services, devEnv, installers, pgOptions);
            Assert.Equal(0, seedCode);

            var statusCode = await DevCliCommands.ExecuteAsync(["--dev-db-status"], devFactory.Services, devEnv, installers, pgOptions);
            Assert.Equal(0, statusCode);

            // --dev-reset MUST refuse non-loopback PostgreSQL host even in Development (exit 2)
            var remotePgOptions = new PostgresConnectionOptions
            {
                MigrationConnectionString = "Host=192.168.10.50;Port=5432;Database=dicopro_prod;Username=migrator;Password=test",
                AppConnectionString = devCliDb.AppConnectionString,
                AppRoleName = devCliDb.AppRoleName
            };
            var remoteResetBlocked = await DevCliCommands.ExecuteAsync(["--dev-reset", "--confirm-dev"], devFactory.Services, devEnv, installers, remotePgOptions);
            Assert.Equal(2, remoteResetBlocked);

            // Verify seeded database has 12 members, LIVE_OPERATIONS, and balanced Trial Balance!
            await using var conn = new NpgsqlConnection(devCliDb.AppConnectionString);
            await conn.OpenAsync();
            await using var countCmd = conn.CreateCommand();
            countCmd.CommandText = "SELECT COUNT(*) FROM membership.members;";
            Assert.Equal(12L, (long)(await countCmd.ExecuteScalarAsync())!);

            await using var stateCmd = conn.CreateCommand();
            stateCmd.CommandText = "SELECT onboarding_state FROM platform.office_profiles LIMIT 1;";
            Assert.Equal(OnboardingStates.LiveOperations, (string)(await stateCmd.ExecuteScalarAsync())!);
        }
    }

    // 7. MFA Setup Password Guard & Already-Enabled 409 Conflict (never clears totp_enabled)
    [Fact]
    public async Task MfaSetupGuard_RejectsWrongPassword_RejectsAlreadyEnabledWithoutClearingFlag_AndTracksMfaStatus()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("mfaguard");
        await using var factory = TestHostFactory.Create(db);
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_mfaguard",
            fullName = "Branch Head MFA Guard",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_mfaguard", password = "StrongPassword123!" });

        // Wrong password on /mfa/setup returns 401
        var badPwdSetup = await bhClient.PostAsJsonAsync("/api/v1/auth/mfa/setup", new { currentPassword = "WrongPassword!" });
        Assert.Equal(HttpStatusCode.Unauthorized, badPwdSetup.StatusCode);

        // Correct password initiates enrollment -> verify enables MFA
        var setupResp = await bhClient.PostAsJsonAsync("/api/v1/auth/mfa/setup", new { currentPassword = "StrongPassword123!" });
        Assert.Equal(HttpStatusCode.OK, setupResp.StatusCode);
        var setup = await setupResp.Content.ReadFromJsonAsync<MfaSetupResult>();
        var code = TotpAuthenticator.ComputeCode(setup!.SecretBase32, DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.NoContent, (await bhClient.PostAsJsonAsync("/api/v1/auth/mfa/verify", new { totpCode = code })).StatusCode);

        // GET /auth/me reflects mfaEnabled == true
        var meJson = await bhClient.GetFromJsonAsync<JsonElement>("/api/v1/auth/me");
        Assert.True(meJson.GetProperty("mfaEnabled").GetBoolean());

        // Calling /mfa/setup again while MFA is active MUST return 409 MFA_ALREADY_ENABLED and keep totp_enabled == TRUE
        var reEnrollResp = await bhClient.PostAsJsonAsync("/api/v1/auth/mfa/setup", new { currentPassword = "StrongPassword123!" });
        Assert.Equal(HttpStatusCode.Conflict, reEnrollResp.StatusCode);
        Assert.Contains("MFA_ALREADY_ENABLED", await reEnrollResp.Content.ReadAsStringAsync());

        await using var conn = new NpgsqlConnection(db.AppConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT totp_enabled FROM platform.staff_users WHERE username = 'bh_mfaguard';";
        Assert.True((bool)(await cmd.ExecuteScalarAsync())!);
    }

    // 8. TOTP Login Brute-Force Lockout (5 failed authenticator attempts lock account for 15 minutes)
    [Fact]
    public async Task TotpLoginBruteForce_LocksAccountAfterFiveFailedAuthenticatorAttempts()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("mfalock");
        await using var factory = TestHostFactory.Create(db);
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_mfalock",
            fullName = "Branch Head Lockout",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_mfalock", password = "StrongPassword123!" });

        var setup = await (await bhClient.PostAsJsonAsync("/api/v1/auth/mfa/setup", new { currentPassword = "StrongPassword123!" }))
            .Content.ReadFromJsonAsync<MfaSetupResult>();
        var enrollCode = TotpAuthenticator.ComputeCode(setup!.SecretBase32, DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.NoContent, (await bhClient.PostAsJsonAsync("/api/v1/auth/mfa/verify", new { totpCode = enrollCode })).StatusCode);

        using var attackerClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var badCode = enrollCode == "000000" ? "999999" : "000000";
        for (var i = 0; i < 5; i++)
        {
            var resp = await attackerClient.PostAsJsonAsync("/api/v1/auth/login", new
            {
                username = "bh_mfalock",
                password = "StrongPassword123!",
                totpCode = badCode
            });
            Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        }

        // Verify PostgreSQL persisted failed_login_count == 5 AND locked_until_utc IS NOT NULL
        await using var conn = new NpgsqlConnection(db.AppConnectionString);
        await conn.OpenAsync();
        await using var checkCmd = conn.CreateCommand();
        checkCmd.CommandText = "SELECT failed_login_count, locked_until_utc FROM platform.staff_users WHERE username = 'bh_mfalock';";
        await using (var reader = await checkCmd.ExecuteReaderAsync())
        {
            Assert.True(await reader.ReadAsync());
            Assert.Equal(5, reader.GetInt32(0));
            Assert.False(reader.IsDBNull(1));
        }

        // Even a valid recovery code is rejected while account is locked!
        var lockedResp = await attackerClient.PostAsJsonAsync("/api/v1/auth/login", new
        {
            username = "bh_mfalock",
            password = "StrongPassword123!",
            recoveryCode = setup.RecoveryCodes[0]
        });
        Assert.Equal(HttpStatusCode.Unauthorized, lockedResp.StatusCode);
    }

    // 9. Disable MFA via Single-Use Recovery Code (and reject already-consumed recovery code)
    [Fact]
    public async Task DisableTotpMfa_SucceedsWithSingleUseRecoveryCode_AndRejectsReusingSpentCode()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("mfadis");
        await using var factory = TestHostFactory.Create(db);
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_mfadis",
            fullName = "Branch Head Disable",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_mfadis", password = "StrongPassword123!" });

        var setup = await (await bhClient.PostAsJsonAsync("/api/v1/auth/mfa/setup", new { currentPassword = "StrongPassword123!" }))
            .Content.ReadFromJsonAsync<MfaSetupResult>();
        var enrollCode = TotpAuthenticator.ComputeCode(setup!.SecretBase32, DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.NoContent, (await bhClient.PostAsJsonAsync("/api/v1/auth/mfa/verify", new { totpCode = enrollCode })).StatusCode);

        // Consume RecoveryCodes[0] via login
        using var recoveryClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        Assert.Equal(HttpStatusCode.OK, (await recoveryClient.PostAsJsonAsync("/api/v1/auth/login", new
        {
            username = "bh_mfadis",
            password = "StrongPassword123!",
            recoveryCode = setup.RecoveryCodes[0]
        })).StatusCode);

        // Attempting to disable MFA with the already-spent RecoveryCodes[0] MUST fail (422)
        var spentDisable = await recoveryClient.PostAsJsonAsync("/api/v1/auth/mfa/disable", new
        {
            currentPassword = "StrongPassword123!",
            recoveryCode = setup.RecoveryCodes[0]
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, spentDisable.StatusCode);

        // Disabling MFA with unused RecoveryCodes[1] succeeds (204) and flips mfaEnabled == false!
        var validDisable = await recoveryClient.PostAsJsonAsync("/api/v1/auth/mfa/disable", new
        {
            currentPassword = "StrongPassword123!",
            recoveryCode = setup.RecoveryCodes[1]
        });
        Assert.Equal(HttpStatusCode.NoContent, validDisable.StatusCode);

        var meAfter = await recoveryClient.GetFromJsonAsync<JsonElement>("/api/v1/auth/me");
        Assert.False(meAfter.GetProperty("mfaEnabled").GetBoolean());
    }

    // 10. Concurrent ReleaseLoanAsync + RecordDepositAsync on Same Member + Cash Account (Zero AB-BA Deadlock 40P01 & 0.00 Parity)
    [Fact]
    public async Task ConcurrentLoanReleaseAndCapitalDeposit_SameMemberAndCashAccount_ZeroDeadlocksAndExactGlParity()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("deadlock");
        await using var factory = TestHostFactory.Create(db);
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var loClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_deadlock",
            fullName = "Branch Head Concurrency",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_deadlock", password = "StrongPassword123!" });
        await TestHostFactory.CreateAndActivateStaffAsync(bhClient, loClient, "lo_deadlock", "Loan Officer", "LoanOfficerPassword123!", CooperativeRoles.LoanOfficer);

        var accounts = await TestHostFactory.CompleteOnboardingToLiveAsync(bhClient);
        var cashOnHand = accounts.Single(a => a.AccountCode == "CASH_ON_HAND");

        // Fund vault with ₱200,000 so all 4 releases succeed comfortably
        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostJsonIdempotentAsync("/api/v1/treasury/receipts", new
        {
            cashBankAccountId = cashOnHand.Id,
            businessDate = "2026-07-01",
            amount = 200_000.00m,
            creditSystemRole = SystemAccountRoles.ReservesUndividedSurplus,
            counterpartyName = "Concurrency Seed Vault",
            description = "Seed cash"
        })).StatusCode);

        var member = await (await bhClient.PostAsJsonAsync("/api/v1/members", new
        {
            memberCode = "DCP-9101",
            firstName = "Danilo",
            lastName = "Serrano",
            membershipType = MembershipTypes.Regular,
            membershipStatus = MembershipStatuses.Active,
            dateJoined = "2024-01-15"
        })).Content.ReadFromJsonAsync<MemberSummaryDto>();

        // Pre-approve 4 DIMINISHING_LOAN applications (each locks BOTH CBU + SAVINGS + Cash on Hand during release!)
        var approvedLoanIds = new List<Guid>();
        for (var i = 1; i <= 4; i++)
        {
            var applied = await (await loClient.PostJsonIdempotentAsync("/api/v1/loans", new
            {
                memberId = member!.Id,
                productCode = "DIMINISHING_LOAN",
                principalAmount = 10_000.00m,
                purpose = $"Concurrent release test #{i}",
                applicationDate = "2026-07-01"
            })).Content.ReadFromJsonAsync<LoanDto>();
            Assert.Equal(HttpStatusCode.OK, (await bhClient.PostIdempotentAsync($"/api/v1/loans/{applied!.Id}/approve")).StatusCode);
            approvedLoanIds.Add(applied.Id);
        }

        // Fire 4 concurrent loan releases + 4 concurrent member capital deposits (2 CBU + 2 SAVINGS) on the EXACT SAME member & cash account!
        var concurrentTasks = new List<Task<HttpResponseMessage>>();
        for (var i = 0; i < approvedLoanIds.Count; i++)
        {
            var loanId = approvedLoanIds[i];
            var cvRef = $"CV-CONC-REL-{i + 1}";
            concurrentTasks.Add(bhClient.PostJsonIdempotentAsync($"/api/v1/loans/{loanId}/release", new
            {
                cashBankAccountId = cashOnHand.Id,
                releaseDate = "2026-07-02",
                cvRef
            }));

            var acctType = i % 2 == 0 ? CapitalAccountTypes.Cbu : CapitalAccountTypes.Savings;
            var orRef = $"OR-CONC-DEP-{i + 1}";
            concurrentTasks.Add(bhClient.PostJsonIdempotentAsync("/api/v1/capital/deposits", new
            {
                memberId = member!.Id,
                accountType = acctType,
                cashBankAccountId = cashOnHand.Id,
                businessDate = "2026-07-02",
                amount = 1_000.00m,
                orRef
            }));
        }

        var results = await Task.WhenAll(concurrentTasks);
        Assert.All(results, r => Assert.True(
            r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created,
            $"Concurrent release/deposit failed with {(int)r.StatusCode}: {r.Content.ReadAsStringAsync().GetAwaiter().GetResult()}"));

        // Verify exact balances: CBU = 4*100 (1% retention) + 2*1000 = 2,400; Savings = 4*50 (0.5% retention) + 2*1000 = 2,200; Parity Variance == 0.00!
        var capAccts = await bhClient.GetFromJsonAsync<List<CapitalAccountDto>>($"/api/v1/capital/members/{member!.Id}/accounts");
        Assert.NotNull(capAccts);
        Assert.Equal(2_400.00m, capAccts.Single(a => a.AccountType == CapitalAccountTypes.Cbu).CurrentBalance);
        Assert.Equal(2_200.00m, capAccts.Single(a => a.AccountType == CapitalAccountTypes.Savings).CurrentBalance);

        var parity = await bhClient.GetFromJsonAsync<FullParityReportDto>("/api/v1/accounting/parity");
        Assert.NotNull(parity);
        Assert.True(parity!.TrialBalanceBalanced);
        Assert.Equal(0.00m, parity.TrialBalanceDifference);
        Assert.True(parity.AllSubledgersReconciled);
    }

    // 11. Read-Only Staff Roster & Treasury Cash Transactions Register: Strict RBAC (401/403/200) & Zero Secret Exposure
    [Fact]
    public async Task StaffRosterAndTreasuryTransactions_EnforceStrictRbac_ZeroSecretExposure_AndFeedOfficialPdfs()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("readonlyux");
        await using var factory = TestHostFactory.Create(db);
        using var anonClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var cashierClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var salesClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var auditClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_ux",
            fullName = "Branch Head UX",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_ux", password = "StrongPassword123!" });

        await TestHostFactory.CreateAndActivateStaffAsync(bhClient, cashierClient, "cashier_ux", "Counter Cashier", "CashierPassword123!", CooperativeRoles.Cashier);
        await TestHostFactory.CreateAndActivateStaffAsync(bhClient, salesClient, "sales_ux", "Trading Clerk", "SalesPassword123!", CooperativeRoles.SalesClerk);
        await TestHostFactory.CreateAndActivateStaffAsync(bhClient, auditClient, "audit_ux", "Audit Committee", "AuditPassword123!", CooperativeRoles.AuditOversight);

        // Enable MFA on BranchHead to verify mfaEnabled projection while guaranteeing secret columns are NEVER returned
        var mfaSetup = await (await bhClient.PostAsJsonAsync("/api/v1/auth/mfa/setup", new { currentPassword = "StrongPassword123!" }))
            .Content.ReadFromJsonAsync<MfaSetupResult>();
        var code = TotpAuthenticator.ComputeCode(mfaSetup!.SecretBase32, DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.NoContent, (await bhClient.PostAsJsonAsync("/api/v1/auth/mfa/verify", new { totpCode = code })).StatusCode);

        var accounts = await TestHostFactory.CompleteOnboardingToLiveAsync(bhClient);
        var cashOnHand = accounts.Single(a => a.AccountCode == "CASH_ON_HAND");

        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostJsonIdempotentAsync("/api/v1/treasury/receipts", new
        {
            cashBankAccountId = cashOnHand.Id,
            businessDate = "2026-07-01",
            amount = 1_500.00m,
            creditSystemRole = SystemAccountRoles.OtherOperatingIncome,
            counterpartyName = "Juan Santos",
            description = "Membership ID replacement fee",
            orRef = "OR-TXLIST-001"
        })).StatusCode);

        // 1. Unauthenticated requests -> 401
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync("/api/v1/platform/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync("/api/v1/treasury/transactions?limit=50")).StatusCode);

        // 2. Denied roles -> 403
        Assert.Equal(HttpStatusCode.Forbidden, (await cashierClient.GetAsync("/api/v1/platform/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await salesClient.GetAsync("/api/v1/platform/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await salesClient.GetAsync("/api/v1/treasury/transactions?limit=50")).StatusCode);

        // 3. Authorized GET /api/v1/platform/users -> 200, includes mfaEnabled, ZERO secret fields in JSON
        var usersResp = await auditClient.GetAsync("/api/v1/platform/users");
        Assert.Equal(HttpStatusCode.OK, usersResp.StatusCode);
        var usersRawJson = await usersResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("passwordHash", usersRawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("password_hash", usersRawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("totpSecret", usersRawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("recovery", usersRawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(mfaSetup.SecretBase32, usersRawJson, StringComparison.Ordinal);

        var users = await usersResp.Content.ReadFromJsonAsync<List<StaffUserDto>>();
        Assert.NotNull(users);
        Assert.Equal(4, users.Count);
        Assert.True(users.Single(u => u.Username == "bh_ux").MfaEnabled);
        Assert.False(users.Single(u => u.Username == "cashier_ux").MfaEnabled);

        // 4. Authorized GET /api/v1/treasury/transactions -> 200 for Cashier & BranchHead, returns joined account metadata, feeds Payment Slip PDF
        var txResp = await cashierClient.GetAsync("/api/v1/treasury/transactions?limit=50");
        Assert.Equal(HttpStatusCode.OK, txResp.StatusCode);
        var txList = await txResp.Content.ReadFromJsonAsync<List<CashTransactionListItemDto>>();
        Assert.NotNull(txList);
        var receiptRow = txList.Single(t => t.OrCvRef == "OR-TXLIST-001");
        Assert.Equal("CASH_ON_HAND", receiptRow.AccountCode);
        Assert.Equal("Cash on Hand", receiptRow.AccountName);
        Assert.Equal("RECEIPT", receiptRow.Direction);
        Assert.Equal(1_500.00m, receiptRow.Amount);

        var slipPdfResp = await cashierClient.PostAsJsonAsync("/api/v1/documents/payment-slip.pdf", new
        {
            cashTransactionId = receiptRow.Id,
            remarks = "Reprinted from Cash Register"
        });
        Assert.Equal(HttpStatusCode.OK, slipPdfResp.StatusCode);
        var pdfBytes = await slipPdfResp.Content.ReadAsByteArrayAsync();
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdfBytes, 0, 5));
    }

    private static string BuildPilotMembersCsv(int count)
    {
        var sb = new StringBuilder();
        sb.AppendLine("member_code,first_name,middle_name,last_name,membership_type,membership_status,date_joined,municipality,province,contact_number,ncfrs_registered,ncfrs_number,is_coconut_farmer,is_rice_farmer,farm_area_hectares");
        for (var i = 1; i <= count; i++)
        {
            sb.AppendLine($"PLG-{i:D4},Pilot{i},M,Member{i},REGULAR,ACTIVE,2024-01-10,Dimiao,Bohol,0917200{i:D4},false,,false,false,");
        }

        return sb.ToString();
    }

    private sealed class FakeHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "DiCoPro.Host";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
