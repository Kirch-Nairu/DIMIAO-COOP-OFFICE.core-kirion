using DiCoPro.BuildingBlocks;
using Npgsql;

namespace DiCoPro.Host.Infrastructure;

public sealed class PostgresConnectionOptions
{
    public string MigrationConnectionString { get; init; } = string.Empty;
    public string AppConnectionString { get; init; } = string.Empty;
    public string AppRoleName { get; init; } = "dicopro_app";
    public bool AutoMigrateOnStartup { get; init; } = true;
}

public sealed class PostgresUnitOfWork : IUnitOfWork
{
    private readonly NpgsqlDataSource _dataSource;
    private NpgsqlConnection? _connection;
    private NpgsqlTransaction? _transaction;

    public PostgresUnitOfWork(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public NpgsqlConnection Connection =>
        _connection ?? throw new InvalidOperationException("UnitOfWork connection has not been opened. Call OpenAsync first.");

    public NpgsqlTransaction? CurrentTransaction => _transaction;

    public bool HasActiveTransaction => _transaction is not null;

    public async Task OpenAsync(CancellationToken cancellationToken)
    {
        if (_connection is not null)
        {
            return;
        }

        _connection = await _dataSource.OpenConnectionAsync(cancellationToken);
    }

    public async Task<NpgsqlTransaction> BeginTransactionAsync(CancellationToken cancellationToken)
    {
        await OpenAsync(cancellationToken);
        if (_transaction is not null)
        {
            throw new InvalidOperationException("A database transaction is already active on this UnitOfWork. Check HasActiveTransaction before starting a nested transaction.");
        }

        _transaction = await Connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken);
        return _transaction;
    }

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        if (_transaction is null)
        {
            return;
        }

        await _transaction.CommitAsync(cancellationToken);
        await _transaction.DisposeAsync();
        _transaction = null;
    }

    public async Task RollbackAsync(CancellationToken cancellationToken)
    {
        if (_transaction is null)
        {
            return;
        }

        try
        {
            await _transaction.RollbackAsync(CancellationToken.None);
        }
        finally
        {
            await _transaction.DisposeAsync();
            _transaction = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_transaction is not null)
        {
            await _transaction.DisposeAsync();
            _transaction = null;
        }

        if (_connection is not null)
        {
            await _connection.DisposeAsync();
            _connection = null;
        }
    }
}

public sealed class InProcessDomainEventDispatcher(IServiceProvider serviceProvider) : IDomainEventDispatcher
{
    public async Task DispatchAsync(IDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        var handlerType = typeof(IDomainEventHandler<>).MakeGenericType(domainEvent.GetType());
        var handlers = serviceProvider.GetServices(handlerType);
        foreach (var handler in handlers)
        {
            if (handler is null) continue;
            var method = handlerType.GetMethod(nameof(IDomainEventHandler<IDomainEvent>.HandleAsync))!;
            var task = (Task)method.Invoke(handler, [domainEvent, cancellationToken])!;
            await task;
        }
    }
}
