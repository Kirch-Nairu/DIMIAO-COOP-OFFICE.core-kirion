namespace DiCoPro.BuildingBlocks;

/// <summary>
/// Read-only lookup allowing PolicyRules dry-run validation to verify referenced GL system account roles
/// against active Chart of Accounts rows without creating module implementation coupling.
/// </summary>
public interface IChartOfAccountsRoleLookup
{
    Task<IReadOnlySet<string>> GetActiveSystemRolesAsync(CancellationToken cancellationToken);
}
