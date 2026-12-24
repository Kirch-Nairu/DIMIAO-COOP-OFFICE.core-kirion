using DiCoPro.BuildingBlocks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DiCoPro.Modules.PlatformTenancy;

public sealed class PlatformTenancyModuleInstaller : IModuleInstaller
{
    public string ModuleName => "PlatformTenancy";
    public string SchemaName => "platform";
    public int MigrationOrder => 20;

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
    }

    public async Task EnsureSchemaAsync(NpgsqlConnection migrationConnection, string appRoleName, CancellationToken cancellationToken)
    {
        await using var cmd = migrationConnection.CreateCommand();
        cmd.CommandText = "CREATE SCHEMA IF NOT EXISTS \"platform\"; GRANT USAGE ON SCHEMA \"platform\" TO \"" + appRoleName + "\";";
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}
