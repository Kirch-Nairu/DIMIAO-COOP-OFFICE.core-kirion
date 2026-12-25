using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.Documents.Contracts;
using Npgsql;
using NpgsqlTypes;

namespace DiCoPro.Modules.Documents.Infrastructure;

public sealed class PhysicalSerialRegistryService(
    IUnitOfWork unitOfWork,
    IBusinessClock clock,
    IActorContext actorContext) : IPhysicalSerialRegistryService
{
    public async Task<PhysicalSerialDto> RegisterPhysicalSerialInActiveTxAsync(
        string serialType,
        string serialNo,
        string sourceModule,
        string sourceEntityId,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireAuthenticated();
        var sType = (serialType ?? string.Empty).Trim().ToUpperInvariant();
        var sNo = (serialNo ?? string.Empty).Trim().ToUpperInvariant();

        if (sType is not (PhysicalSerialTypes.BirOr or PhysicalSerialTypes.BirSi or PhysicalSerialTypes.CashVoucher or PhysicalSerialTypes.PromissoryNote))
        {
            throw new DomainRuleException("INVALID_SERIAL_TYPE", $"Unsupported physical serial type '{serialType}'.");
        }

        if (string.IsNullOrWhiteSpace(sNo))
        {
            throw new DomainRuleException("SERIAL_NO_REQUIRED", "Physical serial number is required.");
        }

        var id = Guid.NewGuid();
        var now = clock.UtcNow;

        try
        {
            await using var cmd = unitOfWork.Connection.CreateCommand();
            cmd.Transaction = unitOfWork.CurrentTransaction;
            cmd.CommandText = """
                INSERT INTO documents.serial_registry
                    (id, serial_type, serial_no, source_module, source_entity_id, status, registered_by_user_id, registered_at_utc)
                VALUES
                    (@id, @stype, @sno, @smod, @seid, 'ACTIVE', @uid, @now);
                """;
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("stype", sType);
            cmd.Parameters.AddWithValue("sno", sNo);
            cmd.Parameters.AddWithValue("smod", sourceModule);
            cmd.Parameters.AddWithValue("seid", sourceEntityId);
            cmd.Parameters.AddWithValue("uid", actor.UserId);
            cmd.Parameters.AddWithValue("now", now);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (PostgresException ex) when (ex.SqlState == "23505")
        {
            throw new ConflictOperationException(
                "DUPLICATE_SERIAL_NO",
                $"Physical serial '{sType} {sNo}' has already been used (active or permanently VOIDED) and cannot be reused.");
        }

        return new PhysicalSerialDto(id, sType, sNo, sourceModule, sourceEntityId, now, "ACTIVE", null, null);
    }

    public async Task<int> VoidSerialBySourceInActiveTxAsync(
        string sourceModule,
        string sourceEntityId,
        string reason,
        CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            UPDATE documents.serial_registry
            SET status = 'VOIDED',
                voided_at_utc = @now,
                voided_reason = @reason
            WHERE source_module = @smod
              AND source_entity_id = @seid
              AND status = 'ACTIVE';
            """;
        cmd.Parameters.AddWithValue("now", clock.UtcNow);
        cmd.Parameters.AddWithValue("reason", string.IsNullOrWhiteSpace(reason) ? "Transaction reversed/voided" : reason.Trim());
        cmd.Parameters.AddWithValue("smod", sourceModule);
        cmd.Parameters.AddWithValue("seid", sourceEntityId);
        return await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PhysicalSerialDto>> ListSerialsAsync(string? serialType, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, serial_type, serial_no, source_module, source_entity_id, registered_at_utc, status, voided_at_utc, voided_reason
            FROM documents.serial_registry
            WHERE (@stype IS NULL OR serial_type = @stype)
            ORDER BY registered_at_utc DESC
            LIMIT 200;
            """;
        var st = string.IsNullOrWhiteSpace(serialType) ? null : serialType.Trim().ToUpperInvariant();
        cmd.Parameters.Add(new NpgsqlParameter("stype", NpgsqlDbType.Text) { Value = (object?)st ?? DBNull.Value });

        var list = new List<PhysicalSerialDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new PhysicalSerialDto(
                reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), reader.GetString(4), reader.GetFieldValue<DateTimeOffset>(5),
                reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7),
                reader.IsDBNull(8) ? null : reader.GetString(8)));
        }

        return list;
    }
}
