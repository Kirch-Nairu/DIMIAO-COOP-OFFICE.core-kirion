using DiCoPro.BuildingBlocks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DiCoPro.Modules.AccountingGl;

public sealed class AccountingGlModuleInstaller : IModuleInstaller
{
    public string ModuleName => "AccountingGl";
    public string SchemaName => "accounting";
    public int MigrationOrder => 40;

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
    }

    public async Task EnsureSchemaAsync(NpgsqlConnection migrationConnection, string appRoleName, CancellationToken cancellationToken)
    {
        await using var cmd = migrationConnection.CreateCommand();
        cmd.CommandText = "CREATE SCHEMA IF NOT EXISTS \"accounting\"; GRANT USAGE ON SCHEMA \"accounting\" TO \"" + appRoleName + "\";";
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}
