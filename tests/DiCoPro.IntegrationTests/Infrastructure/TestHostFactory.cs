using System.Net;
using System.Net.Http.Json;
using System.Text;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.Treasury.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace DiCoPro.IntegrationTests.Infrastructure;

public static class TestHostFactory
{
    public const string TestBackupKeyBase64 = "MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY="; // 32-byte test-only key

    public static WebApplicationFactory<Program> Create(
        IsolatedTestDatabase db,
        int idleMinutes = 15,
        string? backupDir = null,
        string? backupKeyBase64 = TestBackupKeyBase64) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, cfg) =>
            {
                var settings = new Dictionary<string, string?>
                {
                    ["DICOPRO_DB_MIGRATION_CONNECTION"] = db.MigrationConnectionString,
                    ["DICOPRO_DB_APP_CONNECTION"] = db.AppConnectionString,
                    ["DICOPRO_DB_APP_ROLE"] = db.AppRoleName,
                    ["DICOPRO_AUTO_MIGRATE"] = "true",
                    ["DICOPRO_SESSION_IDLE_MINUTES"] = idleMinutes.ToString(),
                    ["DICOPRO_PG_BIN_DIR"] = db.PgBinDir,
                    ["DICOPRO_BACKUP_LOCAL_DIR"] = backupDir ?? Path.Combine(Path.GetTempPath(), $"dicopro-test-bkp-{db.DatabaseName}"),
                    ["DICOPRO_BACKUP_KEY_BASE64"] = backupKeyBase64
                };
                cfg.AddInMemoryCollection(settings);
            });
        });

    public static async Task<HttpResponseMessage> PostJsonIdempotentAsync(
        this HttpClient client,
        string url,
        object body,
        string? idempotencyKey = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(body)
        };
        req.Headers.Add("Idempotency-Key", idempotencyKey ?? Guid.NewGuid().ToString());
        return await client.SendAsync(req);
    }

    public static async Task<HttpResponseMessage> PostIdempotentAsync(
        this HttpClient client,
        string url,
        string? idempotencyKey = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Add("Idempotency-Key", idempotencyKey ?? Guid.NewGuid().ToString());
        return await client.SendAsync(req);
    }

    public static async Task CreateAndActivateStaffAsync(
        HttpClient adminClient,
        HttpClient staffClient,
        string username,
        string fullName,
        string initialPassword,
        string role)
    {
        var createResp = await adminClient.PostAsJsonAsync("/api/v1/platform/users", new
        {
            username,
            fullName,
            password = initialPassword,
            role
        });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);

        var loginResp = await staffClient.PostAsJsonAsync("/api/v1/auth/login", new
        {
            username,
            password = initialPassword
        });
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);

        var changeResp = await staffClient.PostAsJsonAsync("/api/v1/auth/change-password", new
        {
            currentPassword = initialPassword,
            newPassword = initialPassword + "Rot1!"
        });
        Assert.Equal(HttpStatusCode.NoContent, changeResp.StatusCode);
    }

    /// <summary>
    /// Completes the authentic guided onboarding sequence (Baseline Policies -> COA -> Treasury -> 10-Member Pilot -> Pilot Sign-Off -> Cut-Off -> Opening Balance Lock)
    /// so operational financial tests execute inside a genuine LIVE_OPERATIONS state.
    /// </summary>
    public static async Task<List<CashBankAccountDto>> CompleteOnboardingToLiveAsync(
        HttpClient bhClient,
        HttpClient? cutOffPreparerClient = null)
    {
        if (cutOffPreparerClient is null)
        {
            var profResp = await bhClient.PutAsJsonAsync("/api/v1/platform/onboarding/office-profile", new
            {
                cooperativeName = "DiCoPro MPC",
                branchName = "Dimiao Main Office",
                cdaRegistrationNo = "9520-07001942",
                municipality = "Dimiao",
                province = "Bohol",
                fiscalYearStartMonth = 1,
                memberIdPrefix = "DCP-",
                memberIdPadLength = 4,
                memberCapacity = 1200,
                smallBranchOverrideEnabled = true
            });
            Assert.Equal(HttpStatusCode.OK, profResp.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostAsJsonAsync("/api/v1/policies/seed-baseline", new { boardResolutionRef = "BR-2026-001" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostAsJsonAsync("/api/v1/accounting/coa/load-preset", new { presetName = CoaPresets.CdaMc202224 })).StatusCode);
        var treasuryResp = await bhClient.PostAsync("/api/v1/treasury/accounts/seed-defaults", null);
        Assert.Equal(HttpStatusCode.Created, treasuryResp.StatusCode);
        var accounts = await treasuryResp.Content.ReadFromJsonAsync<List<CashBankAccountDto>>();

        var pilotMembers = new StringBuilder();
        pilotMembers.AppendLine("member_code,first_name,middle_name,last_name,membership_type,membership_status,date_joined,municipality,province,contact_number,ncfrs_registered,ncfrs_number,is_coconut_farmer,is_rice_farmer,farm_area_hectares");
        for (var i = 1; i <= 10; i++)
        {
            pilotMembers.AppendLine($"PLT-{i:D4},Pilot{i},M,Member{i},REGULAR,ACTIVE,2024-01-10,Dimiao,Bohol,0917100{i:D4},false,,false,false,");
        }

        var preparer = cutOffPreparerClient ?? bhClient;
        Assert.Equal(HttpStatusCode.Created, (await preparer.PostAsJsonAsync("/api/v1/migration/pilot-import", new
        {
            cutOffDate = "2026-01-01",
            membersCsv = pilotMembers.ToString(),
            openingBalancesCsv = string.Empty,
            cashBankCsv = string.Empty
        })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostAsJsonAsync("/api/v1/migration/pilot-signoff", new
        {
            notes = "Verified 10-member greenfield pilot."
        })).StatusCode);

        Assert.Equal(HttpStatusCode.Created, (await preparer.PostAsJsonAsync("/api/v1/migration/cutoff-import", new
        {
            cutOffDate = "2026-01-01",
            membersCsv = string.Empty,
            openingBalancesCsv = string.Empty,
            cashBankCsv = string.Empty
        })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostAsJsonAsync("/api/v1/migration/lock-opening-balances", new
        {
            boardResolutionRef = "BR-2026-LIVE-LOCK",
            remarks = "Opening balance parity locked for live operations."
        })).StatusCode);

        return accounts!;
    }
}
