using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DiCoPro.BuildingBlocks;

/// <summary>
/// Contract implemented by each bounded Modular Monolith module to register services, endpoints, and its PostgreSQL schema.
/// </summary>
public interface IModuleInstaller
{
    string ModuleName { get; }
    string SchemaName { get; }
    int MigrationOrder { get; }

    void ConfigureServices(IServiceCollection services, IConfiguration configuration);
    void MapEndpoints(IEndpointRouteBuilder endpoints);
    Task EnsureSchemaAsync(NpgsqlConnection migrationConnection, string appRoleName, CancellationToken cancellationToken);
}
