using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.CommercialPatronage.Contracts;

namespace DiCoPro.Modules.CommercialPatronage.Infrastructure;

public sealed class MemberTradeArLookup(IUnitOfWork unitOfWork) : IMemberTradeArLookup
{
    public async Task<decimal> GetMemberOpenTradeArAsync(Guid memberId, CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT COALESCE(SUM(balance_due), 0)
            FROM commercial.patronage_invoices
            WHERE member_id = @mid
              AND payment_status IN ('UNPAID', 'PARTIALLY_PAID');
            """;
        cmd.Parameters.AddWithValue("mid", memberId);
        return Convert.ToDecimal(await cmd.ExecuteScalarAsync(cancellationToken));
    }
}
