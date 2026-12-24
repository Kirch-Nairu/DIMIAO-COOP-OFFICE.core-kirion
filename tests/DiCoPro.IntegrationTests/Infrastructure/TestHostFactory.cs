using DiCoPro.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace DiCoPro.IntegrationTests.Infrastructure;

public static class TestHostFactory
{
    public static WebApplicationFactory<Program> Create(IsolatedTestDatabase db, int idleMinutes = 15) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["DICOPRO_DB_MIGRATION_CONNECTION"] = db.MigrationConnectionString,
                    ["DICOPRO_DB_APP_CONNECTION"] = db.AppConnectionString,
                    ["DICOPRO_DB_APP_ROLE"] = db.AppRoleName,
                    ["DICOPRO_AUTO_MIGRATE"] = "true",
                    ["DICOPRO_SESSION_IDLE_MINUTES"] = idleMinutes.ToString(),
                    ["DICOPRO_PG_BIN_DIR"] = db.PgBinDir
                });
            });
        });
}
