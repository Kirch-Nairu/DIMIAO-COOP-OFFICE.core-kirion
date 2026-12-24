using DiCoPro.BuildingBlocks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DiCoPro.Modules.CapitalDeposits;

public sealed class CapitalDepositsModuleInstaller : IModuleInstaller
{
    public string ModuleName => "CapitalDeposits";
    public string SchemaName => "capital";
    public int MigrationOrder => 70;

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
    }

    public async Task EnsureSchemaAsync(NpgsqlConnection migrationConnection, string appRoleName, CancellationToken cancellationToken)
    {
        await using var cmd = migrationConnection.CreateCommand();
        cmd.CommandText = "CREATE SCHEMA IF NOT EXISTS \"capital\"; GRANT USAGE ON SCHEMA \"capital\" TO \"" + appRoleName + "\";";
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}
