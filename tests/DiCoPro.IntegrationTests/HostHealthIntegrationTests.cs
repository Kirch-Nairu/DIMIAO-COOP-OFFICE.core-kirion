using System.Net;
using System.Net.Http.Json;
using DiCoPro.IntegrationTests.Infrastructure;
using Xunit;

namespace DiCoPro.IntegrationTests;

[Collection("Postgres")]
public sealed class HostHealthIntegrationTests(DisposablePostgresFixture pg)
{
    [Fact]
    public async Task HealthEndpoint_MigratesAllTenSchemasAndReportsUp()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("health");
        await using var factory = TestHostFactory.Create(db);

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
