using DiCoPro.BuildingBlocks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DiCoPro.Modules.PolicyRules;

public sealed class PolicyRulesModuleInstaller : IModuleInstaller
{
    public string ModuleName => "PolicyRules";
    public string SchemaName => "policy";
    public int MigrationOrder => 30;

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
    }

    public async Task EnsureSchemaAsync(NpgsqlConnection migrationConnection, string appRoleName, CancellationToken cancellationToken)
    {
        await using var cmd = migrationConnection.CreateCommand();
        cmd.CommandText = "CREATE SCHEMA IF NOT EXISTS \"policy\"; GRANT USAGE ON SCHEMA \"policy\" TO \"" + appRoleName + "\";";
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}
