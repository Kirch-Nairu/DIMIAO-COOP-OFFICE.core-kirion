using System.Net;
using System.Net.Http.Json;
using DiCoPro.BuildingBlocks;
using DiCoPro.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Xunit;

namespace DiCoPro.IntegrationTests;

public sealed class PlatformAuthAndAuditIntegrationTests(DisposablePostgresFixture pg) : IClassFixture<DisposablePostgresFixture>
{
    private WebApplicationFactory<Program> CreateFactory(int idleMinutes = 15) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["DICOPRO_DB_MIGRATION_CONNECTION"] = pg.MigrationConnectionString,
                    ["DICOPRO_DB_APP_CONNECTION"] = pg.AppConnectionString,
                    ["DICOPRO_DB_APP_ROLE"] = pg.AppRoleName,
                    ["DICOPRO_AUTO_MIGRATE"] = "true",
                    ["DICOPRO_SESSION_IDLE_MINUTES"] = idleMinutes.ToString()
                });
            });
        });

    [Fact]
    public async Task AuthLifecycle_Rbac_Lockout_Idempotency_And_AppendOnlyAudit_EnforcedByPostgres()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        // 1. Bootstrap initial BranchHead admin
        var bootResp = await client.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "branchhead_v2",
            fullName = "Elena Villanueva",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        Assert.Equal(HttpStatusCode.Created, bootResp.StatusCode);

        // Second bootstrap attempt must fail with 409 Conflict
        var dupBoot = await client.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "second_admin",
            fullName = "Intruder",
            password = "StrongPassword123!",
            role = CooperativeRoles.SystemAdmin
        });
        Assert.Equal(HttpStatusCode.Conflict, dupBoot.StatusCode);

        // 2. Login as BranchHead and verify /auth/me
        var loginResp = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            username = "branchhead_v2",
            password = "StrongPassword123!"
        });
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);

        var meResp = await client.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.OK, meResp.StatusCode);

        // 3. Create Cashier with Idempotency-Key and prove exact replay + payload-mismatch 409
        var idemKey = Guid.NewGuid().ToString();
        using (var req1 = new HttpRequestMessage(HttpMethod.Post, "/api/v1/platform/users")
        {
            Content = JsonContent.Create(new { username = "cashier_v2", fullName = "Marisol Bautista", password = "CashierPassword123!", role = CooperativeRoles.Cashier })
        })
        {
            req1.Headers.Add("Idempotency-Key", idemKey);
            var r1 = await client.SendAsync(req1);
            Assert.Equal(HttpStatusCode.Created, r1.StatusCode);
        }

        using (var reqReplay = new HttpRequestMessage(HttpMethod.Post, "/api/v1/platform/users")
        {
            Content = JsonContent.Create(new { username = "cashier_v2", fullName = "Marisol Bautista", password = "CashierPassword123!", role = CooperativeRoles.Cashier })
        })
        {
            reqReplay.Headers.Add("Idempotency-Key", idemKey);
            var rReplay = await client.SendAsync(reqReplay);
            Assert.Equal(HttpStatusCode.Created, rReplay.StatusCode);
            Assert.True(rReplay.Headers.Contains("X-Idempotent-Replay"));
        }

        using (var reqMismatch = new HttpRequestMessage(HttpMethod.Post, "/api/v1/platform/users")
        {
            Content = JsonContent.Create(new { username = "different_user", fullName = "Other", password = "CashierPassword123!", role = CooperativeRoles.Cashier })
        })
        {
            reqMismatch.Headers.Add("Idempotency-Key", idemKey);
            var rMismatch = await client.SendAsync(reqMismatch);
            Assert.Equal(HttpStatusCode.Conflict, rMismatch.StatusCode);
        }

        // 4. Complete Onboarding Steps 1 and 2
        var step1 = await client.PutAsJsonAsync("/api/v1/platform/onboarding/office-profile", new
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
            smallBranchOverrideEnabled = false
        });
        Assert.Equal(HttpStatusCode.OK, step1.StatusCode);

        var step2 = await client.PutAsJsonAsync("/api/v1/platform/onboarding/modules", new
        {
            enabledModules = new[] { "Membership", "AgriNcfrs", "CbuShareCapital", "Savings", "Lending", "CommercialPatronage", "Treasury", "AccountingGl", "Documents" }
        });
        Assert.Equal(HttpStatusCode.OK, step2.StatusCode);

        // 5. Logout and prove session is revoked server-side
        var logoutResp = await client.PostAsync("/api/v1/auth/logout", null);
        Assert.Equal(HttpStatusCode.NoContent, logoutResp.StatusCode);
        var meAfterLogout = await client.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, meAfterLogout.StatusCode);

        // 6. Login as Cashier -> denied access to /api/v1/audit/events and /api/v1/platform/users (403 Forbidden)
        using var cashierClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var cashierLogin = await cashierClient.PostAsJsonAsync("/api/v1/auth/login", new
        {
            username = "cashier_v2",
            password = "CashierPassword123!"
        });
        Assert.Equal(HttpStatusCode.OK, cashierLogin.StatusCode);

        var deniedAudit = await cashierClient.GetAsync("/api/v1/audit/events");
        Assert.Equal(HttpStatusCode.Forbidden, deniedAudit.StatusCode);
        var deniedUsers = await cashierClient.GetAsync("/api/v1/platform/users");
        Assert.Equal(HttpStatusCode.Forbidden, deniedUsers.StatusCode);

        // 7. Brute-force lockout after 5 wrong passwords on a dedicated user
        using var bruteClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        for (var i = 0; i < 5; i++)
        {
            var bad = await bruteClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "cashier_v2", password = "WrongPassword!" });
            Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
        }

        var lockedAttempt = await bruteClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "cashier_v2", password = "CashierPassword123!" });
        Assert.Equal(HttpStatusCode.Unauthorized, lockedAttempt.StatusCode);
        var lockedBody = await lockedAttempt.Content.ReadAsStringAsync();
        Assert.Contains("locked", lockedBody, StringComparison.OrdinalIgnoreCase);

        // 8. Database-level immutability proof: dicopro_app CANNOT UPDATE or DELETE audit.audit_events
        await using var appConn = new NpgsqlConnection(pg.AppConnectionString);
        await appConn.OpenAsync();
        await using var updateCmd = appConn.CreateCommand();
        updateCmd.CommandText = "UPDATE audit.audit_events SET summary = 'TAMPERED';";
        var pgEx = await Assert.ThrowsAsync<PostgresException>(() => updateCmd.ExecuteNonQueryAsync());
        Assert.Equal("42501", pgEx.SqlState); // insufficient_privilege

        await using var deleteCmd = appConn.CreateCommand();
        deleteCmd.CommandText = "DELETE FROM audit.audit_events;";
        var pgDelEx = await Assert.ThrowsAsync<PostgresException>(() => deleteCmd.ExecuteNonQueryAsync());
        Assert.Equal("42501", pgDelEx.SqlState);
    }
}
