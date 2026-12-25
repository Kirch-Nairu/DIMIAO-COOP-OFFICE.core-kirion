using System.Text.Json;
using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.Lending.Contracts;
using DiCoPro.Modules.PolicyRules.Contracts;

namespace DiCoPro.Modules.Lending.Infrastructure;

public sealed class MemberLoanObligationLookup(IUnitOfWork unitOfWork) : IMemberLoanObligationLookup
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<decimal> GetMemberActiveLoanPrincipalAsync(Guid memberId, CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT COALESCE(SUM(remaining_principal), 0)
            FROM lending.loans
            WHERE member_id = @mid
              AND status IN ('ACTIVE', 'PAST_DUE', 'RESTRUCTURED', 'UNDER_COLLECTION');
            """;
        cmd.Parameters.AddWithValue("mid", memberId);
        return Convert.ToDecimal(await cmd.ExecuteScalarAsync(cancellationToken));
    }

    public async Task<decimal> GetMemberHeldSavingsRetentionAmountAsync(Guid memberId, CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT savings_retention_amount, contract_policy_snapshot_jsonb::text
            FROM lending.loans
            WHERE member_id = @mid
              AND status IN ('ACTIVE', 'PAST_DUE', 'RESTRUCTURED', 'UNDER_COLLECTION')
              AND savings_retention_amount > 0;
            """;
        cmd.Parameters.AddWithValue("mid", memberId);

        var held = 0m;
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var retentionAmt = reader.GetDecimal(0);
            var snapJson = reader.GetString(1);
            try
            {
                var snap = JsonSerializer.Deserialize<LoanProductPolicyPayload>(snapJson, JsonOptions);
                if (snap is not null &&
                    string.Equals(snap.SavingsRetentionHoldMode, SavingsRetentionHoldModes.HoldUntilLoanPaidOff, StringComparison.OrdinalIgnoreCase))
                {
                    held += retentionAmt;
                }
            }
            catch (JsonException)
            {
                // Ignore malformed historical snapshots
            }
        }

        return held;
    }
}
