using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DiCoPro.BuildingBlocks;
using DiCoPro.IntegrationTests.Infrastructure;
using DiCoPro.Modules.PolicyRules.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace DiCoPro.IntegrationTests;

public sealed class PolicyGovernanceIntegrationTests(DisposablePostgresFixture pg) : IClassFixture<DisposablePostgresFixture>
{
    private WebApplicationFactory<Program> CreateFactory() =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["DICOPRO_DB_MIGRATION_CONNECTION"] = pg.MigrationConnectionString,
                    ["DICOPRO_DB_APP_CONNECTION"] = pg.AppConnectionString,
                    ["DICOPRO_DB_APP_ROLE"] = pg.AppRoleName,
                    ["DICOPRO_AUTO_MIGRATE"] = "true"
                });
            });
        });

    [Fact]
    public async Task TieredPolicyGovernance_DryRun_DualControl_And_ImmutableRollback()
    {
        await using var factory = CreateFactory();
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var bkClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_policy",
            fullName = "Branch Head",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_policy", password = "StrongPassword123!" });

        await bhClient.PostAsJsonAsync("/api/v1/platform/users", new
        {
            username = "bk_policy",
            fullName = "Bookkeeper",
            password = "BookkeeperPassword123!",
            role = CooperativeRoles.Bookkeeper
        });
        await bkClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bk_policy", password = "BookkeeperPassword123!" });

        // 1. Seed DiCoPro baseline (v1)
        var seedResp = await bhClient.PostAsJsonAsync("/api/v1/policies/seed-baseline", new { boardResolutionRef = "BR-2026-001" });
        Assert.Equal(HttpStatusCode.Created, seedResp.StatusCode);

        // 2. Dry-Run Simulator: invalid rate (> 25%) rejected; valid ₱10,000 produces exact ₱9,650 net proceeds & balanced Dr/Cr
        var badSim = await bhClient.PostAsJsonAsync("/api/v1/policies/simulate", new
        {
            policyDomain = PolicyDomains.LoanProduct,
            payload = new
            {
                productCode = "REGULAR_LOAN",
                productName = "Bad Loan",
                interestMethod = InterestMethods.FlatAddOn,
                monthlyInterestRate = 0.90m,
                standardTermMonths = 6,
                serviceChargeRate = 0.03m,
                savingsRetentionRate = 0.005m,
                cbuRetentionRate = 0m,
                monthlyPenaltyRate = 0.01m,
                maturityDefaultPenaltyRate = 0.03m,
                restructureMonthlyInterestRate = 0.02m,
                restructureTermMonths = 3,
                maxRestructures = 2,
                paymentAllocationOrder = new[] { "Penalty", "Interest", "Principal" }
            }
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badSim.StatusCode);

        var goodSim = await bhClient.PostAsJsonAsync("/api/v1/policies/simulate", new
        {
            policyDomain = PolicyDomains.LoanProduct,
            payload = new
            {
                productCode = "REGULAR_LOAN",
                productName = "DiCoPro Standard Member Loan",
                interestMethod = InterestMethods.FlatAddOn,
                monthlyInterestRate = 0.02m,
                standardTermMonths = 6,
                serviceChargeRate = 0.03m,
                savingsRetentionRate = 0.005m,
                cbuRetentionRate = 0m,
                monthlyPenaltyRate = 0.01m,
                maturityDefaultPenaltyRate = 0.03m,
                restructureMonthlyInterestRate = 0.02m,
                restructureTermMonths = 3,
                maxRestructures = 2,
                paymentAllocationOrder = new[] { "Penalty", "Interest", "Principal" }
            }
        });
        Assert.Equal(HttpStatusCode.OK, goodSim.StatusCode);
        var preview = await goodSim.Content.ReadFromJsonAsync<PolicyDryRunPreviewDto>();
        Assert.NotNull(preview);
        Assert.True(preview.IsValid);
        Assert.Equal(9_650.00m, preview.SampleNetProceeds);
        Assert.Equal(10_000.00m, preview.TotalDebits);
        Assert.Equal(10_000.00m, preview.TotalCredits);

        // 3. Tier 1 operational list edit publishes unilaterally without Board Resolution
        var tier1Resp = await bhClient.PostAsJsonAsync("/api/v1/policies", new
        {
            policyDomain = PolicyDomains.ControlledList,
            policyKey = "DEFAULT",
            effectiveFrom = "2026-12-24",
            boardResolutionRef = (string?)null,
            payload = new { paymentMethods = new[] { "Cash", "Bank Transfer", "Check", "GCash" } }
        });
        Assert.Equal(HttpStatusCode.Created, tier1Resp.StatusCode);
        using var tier1Json = JsonDocument.Parse(await tier1Resp.Content.ReadAsStringAsync());
        Assert.Equal("ACTIVE", tier1Json.RootElement.GetProperty("version").GetProperty("status").GetString());

        // 4. Tier 2 loan rate change without Board Resolution is rejected (422)
        var missingBr = await bhClient.PostAsJsonAsync("/api/v1/policies", new
        {
            policyDomain = PolicyDomains.LoanProduct,
            policyKey = "REGULAR_LOAN",
            effectiveFrom = "2026-12-24",
            boardResolutionRef = "",
            payload = new
            {
                productCode = "REGULAR_LOAN",
                productName = "Updated Rate",
                interestMethod = InterestMethods.FlatAddOn,
                monthlyInterestRate = 0.025m,
                standardTermMonths = 6,
                serviceChargeRate = 0.03m,
                savingsRetentionRate = 0.005m,
                cbuRetentionRate = 0m,
                monthlyPenaltyRate = 0.01m,
                maturityDefaultPenaltyRate = 0.03m,
                restructureMonthlyInterestRate = 0.02m,
                restructureTermMonths = 3,
                maxRestructures = 2,
                paymentAllocationOrder = new[] { "Penalty", "Interest", "Principal" }
            }
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missingBr.StatusCode);

        // 5. Tier 2 loan rate change WITH Board Resolution enters PENDING_APPROVAL -> self-approval denied (403) -> Bookkeeper approves -> ACTIVE (v2)
        var v2Resp = await bhClient.PostAsJsonAsync("/api/v1/policies", new
        {
            policyDomain = PolicyDomains.LoanProduct,
            policyKey = "REGULAR_LOAN",
            effectiveFrom = "2026-12-24",
            boardResolutionRef = "BR-2026-014",
            payload = new
            {
                productCode = "REGULAR_LOAN",
                productName = "DiCoPro Loan v2",
                interestMethod = InterestMethods.FlatAddOn,
                monthlyInterestRate = 0.025m,
                standardTermMonths = 6,
                serviceChargeRate = 0.03m,
                savingsRetentionRate = 0.005m,
                cbuRetentionRate = 0m,
                monthlyPenaltyRate = 0.01m,
                maturityDefaultPenaltyRate = 0.03m,
                restructureMonthlyInterestRate = 0.02m,
                restructureTermMonths = 3,
                maxRestructures = 2,
                paymentAllocationOrder = new[] { "Penalty", "Interest", "Principal" }
            }
        });
        Assert.Equal(HttpStatusCode.Created, v2Resp.StatusCode);
        using var v2Json = JsonDocument.Parse(await v2Resp.Content.ReadAsStringAsync());
        var v2Id = v2Json.RootElement.GetProperty("version").GetProperty("id").GetGuid();
        Assert.Equal("PENDING_APPROVAL", v2Json.RootElement.GetProperty("version").GetProperty("status").GetString());

        // Maker == Checker MUST fail
        var selfApprove = await bhClient.PostAsync($"/api/v1/policies/{v2Id}/approve", null);
        Assert.Equal(HttpStatusCode.Forbidden, selfApprove.StatusCode);

        // Bookkeeper second approval succeeds
        var bkApprove = await bkClient.PostAsync($"/api/v1/policies/{v2Id}/approve", null);
        Assert.Equal(HttpStatusCode.OK, bkApprove.StatusCode);

        // 6. Immutable rollback to v1 creates v3 referencing v1
        var allPolicies = await bhClient.GetFromJsonAsync<List<PolicyVersionDto>>($"/api/v1/policies?domain={PolicyDomains.LoanProduct}");
        var v1 = allPolicies!.Single(p => p.PolicyKey == "REGULAR_LOAN" && p.VersionNo == 1);
        Assert.Equal("SUPERSEDED", v1.Status);

        var rbResp = await bhClient.PostAsJsonAsync($"/api/v1/policies/{v1.Id}/rollback", new
        {
            effectiveFrom = "2026-12-24",
            boardResolutionRef = "BR-2026-015"
        });
        Assert.Equal(HttpStatusCode.Created, rbResp.StatusCode);
        using var rbJson = JsonDocument.Parse(await rbResp.Content.ReadAsStringAsync());
        var v3Id = rbJson.RootElement.GetProperty("version").GetProperty("id").GetGuid();
        Assert.Equal(3, rbJson.RootElement.GetProperty("version").GetProperty("versionNo").GetInt32());
        Assert.Equal(v1.Id, rbJson.RootElement.GetProperty("version").GetProperty("rollbackFromVersionId").GetGuid());

        var v3Approve = await bkClient.PostAsync($"/api/v1/policies/{v3Id}/approve", null);
        Assert.Equal(HttpStatusCode.OK, v3Approve.StatusCode);
    }
}
