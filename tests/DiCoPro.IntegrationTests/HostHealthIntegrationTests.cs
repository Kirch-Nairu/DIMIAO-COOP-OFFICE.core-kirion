using System.Net;
using System.Net.Http.Json;
using DiCoPro.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace DiCoPro.IntegrationTests;

public sealed class HostHealthIntegrationTests(DisposablePostgresFixture pg) : IClassFixture<DisposablePostgresFixture>
{
    [Fact]
    public async Task HealthEndpoint_MigratesAllTenSchemasAndReportsUp()
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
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

        using var client = factory.CreateClient();
        var response = await client.GetAsync("/api/v1/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<HealthPayload>();
        Assert.NotNull(body);
        Assert.Equal("UP", body.Status);
        Assert.Equal("UP", body.Database);
        Assert.Equal(10, body.Modules.Count);
    }

    private sealed record HealthPayload(string Status, string Database, List<ModuleEntry> Modules);
    private sealed record ModuleEntry(string ModuleName, string SchemaName);
}
