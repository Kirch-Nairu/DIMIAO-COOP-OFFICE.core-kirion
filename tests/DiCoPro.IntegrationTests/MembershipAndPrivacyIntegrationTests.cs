using System.Net;
using System.Net.Http.Json;
using DiCoPro.BuildingBlocks;
using DiCoPro.IntegrationTests.Infrastructure;
using DiCoPro.Modules.AuditPrivacy.Contracts;
using DiCoPro.Modules.Membership.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace DiCoPro.IntegrationTests;

[Collection("Postgres")]
public sealed class MembershipAndPrivacyIntegrationTests(DisposablePostgresFixture pg)
{
    [Fact]
    public async Task MemberRegistry_DuplicateCodeRejected_PiiMaskedAndAudited_MigsEvaluated()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("memb");
        await using var factory = TestHostFactory.Create(db);
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var cashierClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_mem",
            fullName = "Branch Head",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_mem", password = "StrongPassword123!" });

        await TestHostFactory.CreateAndActivateStaffAsync(bhClient, cashierClient, "cash_mem", "Cashier", "CashierPassword123!", CooperativeRoles.Cashier);

        // Seed baseline MIGS policy
        var seedPolicy = await bhClient.PostAsJsonAsync("/api/v1/policies/seed-baseline", new { boardResolutionRef = "BR-2026-001" });
        Assert.Equal(HttpStatusCode.Created, seedPolicy.StatusCode);

        // 1. Register member with explicit code DCP-0001
        var reg1 = await bhClient.PostAsJsonAsync("/api/v1/members", new
        {
            memberCode = "DCP-0001",
            firstName = "Juan",
            middleName = "Santos",
            lastName = "Dela Cruz",
            membershipType = MembershipTypes.Regular,
            membershipStatus = MembershipStatuses.Active,
            dateJoined = "2024-03-15",
            address = "Purok 3, Poblacion",
            municipality = "Dimiao",
            province = "Bohol",
            contactNumber = "09171234567",
            email = "juan@example.ph",
            ncfrsRegistered = true,
            ncfrsNumber = "RSBSA-07-998877",
            isCoconutFarmer = true,
            isRiceFarmer = false,
            farmAreaHectares = 3.25m
        });
        Assert.Equal(HttpStatusCode.Created, reg1.StatusCode);
        var created = await reg1.Content.ReadFromJsonAsync<MemberSummaryDto>();
        Assert.NotNull(created);
        Assert.Equal("DCP-0001", created.MemberCode);
        Assert.Contains("***", created.MaskedContactNumber);
        Assert.DoesNotContain("09171234567", created.MaskedContactNumber);
        Assert.DoesNotContain("RSBSA-07-998877", created.MaskedNcfrsNumber);

        // 2. Duplicate member code rejected (409 Conflict); auto-generated code skips past imported/explicit codes cleanly
        var dup = await bhClient.PostAsJsonAsync("/api/v1/members", new
        {
            memberCode = "DCP-0001",
            firstName = "Duplicate",
            lastName = "Person",
            membershipType = MembershipTypes.Regular,
            membershipStatus = MembershipStatuses.Active,
            dateJoined = "2025-01-01"
        });
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);

        var autoNextResp = await bhClient.PostAsJsonAsync("/api/v1/members", new
        {
            firstName = "AutoSeq",
            lastName = "Member",
            membershipType = MembershipTypes.Regular,
            membershipStatus = MembershipStatuses.Active,
            dateJoined = "2025-01-02"
        });
        Assert.Equal(HttpStatusCode.Created, autoNextResp.StatusCode);
        var autoNext = await autoNextResp.Content.ReadFromJsonAsync<MemberSummaryDto>();
        Assert.NotNull(autoNext);
        Assert.Equal("DCP-0002", autoNext.MemberCode);

        // 3. Common view GET ALWAYS masks PII (even if query params are passed); POST /reveal-pii requires password + reason
        var maskedProfile = await cashierClient.GetFromJsonAsync<MemberProfileDto>($"/api/v1/members/{created.Id}");
        Assert.NotNull(maskedProfile);
        Assert.False(maskedProfile.PiiUnmasked);
        Assert.Contains("Dela Cruz", maskedProfile.FullName);
        Assert.DoesNotContain("09171234567", maskedProfile.ContactNumber);

        var queryBypassAttempt = await bhClient.GetFromJsonAsync<MemberProfileDto>($"/api/v1/members/{created.Id}?unmaskPii=true&reason=Bypass");
        Assert.NotNull(queryBypassAttempt);
        Assert.False(queryBypassAttempt.PiiUnmasked);

        var wrongPassword = await cashierClient.PostAsJsonAsync($"/api/v1/members/{created.Id}/reveal-pii", new
        {
            reason = "Counter verification",
            password = "WrongPassword999!"
        });
        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);

        var noReason = await bhClient.PostAsJsonAsync($"/api/v1/members/{created.Id}/reveal-pii", new
        {
            reason = "",
            password = "StrongPassword123!"
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noReason.StatusCode);

        // 4. Both Cashier and Branch Head can reveal PII with their own password + valid reason -> writes audit.pii_access_logs
        var cashierRevealResp = await cashierClient.PostAsJsonAsync($"/api/v1/members/{created.Id}/reveal-pii", new
        {
            reason = "Counter identity check",
            password = "CashierPassword123!Rot1!"
        });
        Assert.Equal(HttpStatusCode.OK, cashierRevealResp.StatusCode);
        var cashierUnmasked = await cashierRevealResp.Content.ReadFromJsonAsync<MemberProfileDto>();
        Assert.NotNull(cashierUnmasked);
        Assert.True(cashierUnmasked.PiiUnmasked);
        Assert.Equal("09171234567", cashierUnmasked.ContactNumber);

        var bhRevealResp = await bhClient.PostAsJsonAsync($"/api/v1/members/{created.Id}/reveal-pii", new
        {
            reason = "Loan underwriting verification",
            password = "StrongPassword123!"
        });
        Assert.Equal(HttpStatusCode.OK, bhRevealResp.StatusCode);
        var unmasked = await bhRevealResp.Content.ReadFromJsonAsync<MemberProfileDto>();
        Assert.NotNull(unmasked);
        Assert.True(unmasked.PiiUnmasked);
        Assert.Equal("09171234567", unmasked.ContactNumber);
        Assert.Equal("RSBSA-07-998877", unmasked.NcfrsNumber);

        var piiLogs = await bhClient.GetFromJsonAsync<List<PiiAccessLogRecord>>("/api/v1/audit/pii-access?limit=10");
        Assert.NotNull(piiLogs);
        Assert.Contains(piiLogs, l => l.MemberId == created.Id && l.AccessScope == "MEMBER_PROFILE_UNMASKED" && l.Reason.Contains("Counter identity check"));
        Assert.Contains(piiLogs, l => l.MemberId == created.Id && l.AccessScope == "MEMBER_PROFILE_UNMASKED" && l.Reason.Contains("Loan underwriting"));

        // 5. Server-authoritative MIGS evaluation: ignores caller-supplied query params (no spoofing), fails without real CBU/seminar
        var migsBefore = await bhClient.GetFromJsonAsync<MigsAdvisoryDto>($"/api/v1/members/{created.Id}/migs?paidUpCbu=99999&maxPastDueDays=0");
        Assert.NotNull(migsBefore);
        Assert.False(migsBefore.IsGoodStanding);
        Assert.Equal(0m, migsBefore.EvaluatedCbuBalance);
        Assert.Equal(2, migsBefore.Findings.Count); // Real CBU (0) below 1200 + 0 seminars

        var semResp = await bhClient.PostAsJsonAsync($"/api/v1/members/{created.Id}/seminars", new
        {
            seminarTitle = "Annual Ownership & Governance Seminar",
            seminarCategory = "OWNERSHIP",
            hours = 4.0m,
            venue = "Dimiao Barangay Hall"
        });
        Assert.Equal(HttpStatusCode.Created, semResp.StatusCode);

        // After seminar, still fails CBU requirement because server checks real ledger balance (0.00), not spoofed query param
        var migsAfterSeminar = await bhClient.GetFromJsonAsync<MigsAdvisoryDto>($"/api/v1/members/{created.Id}/migs?paidUpCbu=1500&maxPastDueDays=0");
        Assert.NotNull(migsAfterSeminar);
        Assert.Equal(1, migsAfterSeminar.SeminarsAttendedCurrentYear);
        Assert.Equal(0m, migsAfterSeminar.EvaluatedCbuBalance);
        Assert.False(migsAfterSeminar.IsGoodStanding);
        Assert.Single(migsAfterSeminar.Findings);
    }
}
