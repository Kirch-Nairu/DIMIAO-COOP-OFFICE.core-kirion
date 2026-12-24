using DiCoPro.BuildingBlocks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DiCoPro.Modules.Membership;

public sealed class MembershipModuleInstaller : IModuleInstaller
{
    public string ModuleName => "Membership";
    public string SchemaName => "membership";
    public int MigrationOrder => 60;

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
    }

    public async Task EnsureSchemaAsync(NpgsqlConnection migrationConnection, string appRoleName, CancellationToken cancellationToken)
    {
        await using var cmd = migrationConnection.CreateCommand();
        cmd.CommandText = "CREATE SCHEMA IF NOT EXISTS \"membership\"; GRANT USAGE ON SCHEMA \"membership\" TO \"" + appRoleName + "\";";
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}
