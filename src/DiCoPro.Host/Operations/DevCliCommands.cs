using System.Text;
using DiCoPro.BuildingBlocks;
using DiCoPro.Host.Infrastructure;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.CapitalDeposits.Contracts;
using DiCoPro.Modules.CommercialPatronage.Contracts;
using DiCoPro.Modules.Lending.Contracts;
using DiCoPro.Modules.Membership.Contracts;
using DiCoPro.Modules.PlatformTenancy.Contracts;
using DiCoPro.Modules.PlatformTenancy.Infrastructure;
using DiCoPro.Modules.PolicyRules.Infrastructure;
using DiCoPro.Modules.Treasury.Contracts;
using Npgsql;

namespace DiCoPro.Host.Operations;

/// <summary>
/// Developer & Staging CLI utilities for effortless local seeding, staging cut-offs, DB status checks,
/// and clean resets. Destructive or seeding commands are strictly gated to ASPNETCORE_ENVIRONMENT=Development
/// so they can NEVER run accidentally on a production cooperative office server.
/// </summary>
public static class DevCliCommands
{
    public static bool IsDevCliInvocation(string[] args) =>
        args.Any(a => a.StartsWith("--dev-", StringComparison.OrdinalIgnoreCase));

    public static async Task<int> ExecuteAsync(
        string[] args,
        IServiceProvider rootServices,
        IHostEnvironment environment,
        IReadOnlyList<IModuleInstaller> installers,
        PostgresConnectionOptions pgOptions)
    {
        if (args.Contains("--dev-db-status", StringComparer.OrdinalIgnoreCase))
        {
            return await PrintDbStatusAsync(rootServices);
        }

        if (!environment.IsDevelopment())
        {
            Console.Error.WriteLine($"BLOCKED: Dev CLI mutation commands are strictly disabled outside ASPNETCORE_ENVIRONMENT=Development (current: '{environment.EnvironmentName}').");
            return 2;
        }

        if (args.Contains("--dev-reset", StringComparer.OrdinalIgnoreCase))
        {
            if (!args.Contains("--confirm-dev", StringComparer.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine("BLOCKED: Pass --confirm-dev alongside --dev-reset to confirm dropping all 10 local dev schemas.");
                return 2;
            }

            return await ResetDevSchemasAsync(installers, pgOptions);
        }

        if (args.Contains("--dev-seed", StringComparer.OrdinalIgnoreCase))
        {
            var goLive = args.Contains("--live", StringComparer.OrdinalIgnoreCase);
            var memberCount = ParseIntArg(args, "--members", defaultValue: 20);
            return await SeedDevEnvironmentAsync(rootServices, memberCount, promoteToLive: goLive);
        }

        if (args.Contains("--dev-stage-cutoff", StringComparer.OrdinalIgnoreCase))
        {
            var memberCount = ParseIntArg(args, "--members", defaultValue: 25);
            return await SeedDevEnvironmentAsync(rootServices, memberCount, promoteToLive: false);
        }

        Console.Error.WriteLine("Unknown --dev-* command. Supported: --dev-db-status | --dev-seed [--live] [--members N] | --dev-stage-cutoff [--members N] | --dev-reset --confirm-dev");
        return 1;
    }

    private static async Task<int> PrintDbStatusAsync(IServiceProvider rootServices)
    {
        await using var scope = rootServices.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var actorCtx = sp.GetRequiredService<IActorContext>();
        actorCtx.SetActor(new AuthenticatedActor(Guid.Empty, "dev-cli", "Dev CLI Inspector", CooperativeRoles.SystemAdmin, Guid.Empty));

        var uow = sp.GetRequiredService<IUnitOfWork>();
        await uow.OpenAsync(CancellationToken.None);

        var tenancy = sp.GetRequiredService<IPlatformTenancyService>();
        var paritySvc = sp.GetRequiredService<ISubledgerParityReportService>();
        var membership = sp.GetRequiredService<IMembershipService>();

        var staffCount = await QueryScalarIntAsync(uow, "SELECT COUNT(*) FROM platform.staff_users;");
        var loanCount = await QueryScalarIntAsync(uow, "SELECT COUNT(*) FROM lending.loans;");
        var memberCount = await membership.CountMembersAsync(CancellationToken.None);

        string onboardingState = "UNINITIALIZED";
        try
        {
            var office = await tenancy.GetOfficeProfileAsync(CancellationToken.None);
            onboardingState = $"{office.OnboardingState} ({office.CooperativeName} — {office.BranchName})";
        }
        catch (NotFoundDomainException)
        {
        }

        var parity = await paritySvc.GetFullParityReportAsync(CancellationToken.None);

        Console.WriteLine("=== DiCoPro MPC Dev/Staging DB Status ===");
        Console.WriteLine($"Onboarding State : {onboardingState}");
        Console.WriteLine($"Staff Users      : {staffCount}");
        Console.WriteLine($"Members          : {memberCount}");
        Console.WriteLine($"Loans            : {loanCount}");
        Console.WriteLine($"Trial Balance    : {(parity.TrialBalanceBalanced ? "BALANCED" : "UNBALANCED")} (Diff: PHP {parity.TrialBalanceDifference:N2})");
        Console.WriteLine($"Subledger Parity : {(parity.AllSubledgersReconciled ? "ALL RECONCILED" : "VARIANCE DETECTED")}");
        foreach (var check in parity.Checks)
        {
            Console.WriteLine($"  - {check.CheckName,-38} Sub={check.SubledgerBalance,12:N2} | GL={check.GlBalance,12:N2} | Var={check.Variance,8:N2}");
        }

        return 0;
    }

    private static async Task<int> ResetDevSchemasAsync(IReadOnlyList<IModuleInstaller> installers, PostgresConnectionOptions pgOptions)
    {
        if (string.IsNullOrWhiteSpace(pgOptions.MigrationConnectionString))
        {
            Console.Error.WriteLine("DICOPRO_DB_MIGRATION_CONNECTION is not configured.");
            return 1;
        }

        var csb = new NpgsqlConnectionStringBuilder(pgOptions.MigrationConnectionString);
        var host = (csb.Host ?? string.Empty).Trim();
        var isLoopback =
            string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(host, "::1", StringComparison.OrdinalIgnoreCase);
        if (!isLoopback)
        {
            Console.Error.WriteLine($"BLOCKED: --dev-reset is strictly restricted to loopback PostgreSQL hosts (127.0.0.1, localhost, ::1). Refusing target host '{host}'.");
            return 2;
        }

        await using var conn = new NpgsqlConnection(pgOptions.MigrationConnectionString);
        await conn.OpenAsync();

        foreach (var installer in installers.OrderByDescending(m => m.MigrationOrder))
        {
            await using var dropCmd = conn.CreateCommand();
            dropCmd.CommandText = $"DROP SCHEMA IF EXISTS \"{installer.SchemaName}\" CASCADE;";
            await dropCmd.ExecuteNonQueryAsync();
        }

        foreach (var installer in installers.OrderBy(m => m.MigrationOrder))
        {
            await installer.EnsureSchemaAsync(conn, pgOptions.AppRoleName, CancellationToken.None);
        }

        Console.WriteLine($"Dev reset complete: recreated all {installers.Count} PostgreSQL schemas cleanly.");
        return 0;
    }

    private static async Task<int> SeedDevEnvironmentAsync(IServiceProvider rootServices, int totalMembers, bool promoteToLive)
    {
        var count = Math.Clamp(totalMembers, 12, 1200);
        const string devPassword = "DevPassword123!";

        Guid bhUserId, bkUserId;
        await using (var scope = rootServices.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            var tenancy = sp.GetRequiredService<PlatformTenancyService>();
            var actorCtx = sp.GetRequiredService<IActorContext>();

            if (!await tenancy.HasAnyStaffUsersAsync(CancellationToken.None))
            {
                var bh = await tenancy.BootstrapInitialAdminAsync("branchhead", "Elena Villanueva (Dev Branch Head)", devPassword, CooperativeRoles.BranchHead, CancellationToken.None);
                bhUserId = bh.Id;
                actorCtx.SetActor(new AuthenticatedActor(bh.Id, bh.Username, bh.FullName, bh.Role, Guid.NewGuid()));

                var bk = await tenancy.CreateStaffUserAsync("bookkeeper", "Ramon Santos (Dev Bookkeeper)", devPassword, CooperativeRoles.Bookkeeper, CancellationToken.None);
                bkUserId = bk.Id;
                await tenancy.CreateStaffUserAsync("loanofficer", "Carlo Mendoza (Dev Loan Officer)", devPassword, CooperativeRoles.LoanOfficer, CancellationToken.None);
                await tenancy.CreateStaffUserAsync("cashier", "Marisol Bautista (Dev Cashier)", devPassword, CooperativeRoles.Cashier, CancellationToken.None);
                await tenancy.CreateStaffUserAsync("salesclerk", "Liza Reyes (Dev Sales Clerk)", devPassword, CooperativeRoles.SalesClerk, CancellationToken.None);

                // Mark dev seed accounts ready for immediate login in dev environment
                var uow = sp.GetRequiredService<IUnitOfWork>();
                await uow.OpenAsync(CancellationToken.None);
                await using var clearMcp = uow.Connection.CreateCommand();
                clearMcp.CommandText = "UPDATE platform.staff_users SET must_change_password = FALSE;";
                await clearMcp.ExecuteNonQueryAsync();
            }
            else
            {
                Console.WriteLine("Staff users already exist; skipping bootstrap. Run `--dev-reset --confirm-dev` first for a clean re-seed.");
                return await PrintDbStatusAsync(rootServices);
            }

            var policySvc = sp.GetRequiredService<PolicyRulesService>();
            var acctSvc = sp.GetRequiredService<IAccountingGlService>();
            var treasurySvc = sp.GetRequiredService<ITreasuryService>();
            var commercialSvc = sp.GetRequiredService<ICommercialPatronageService>();
            var migrationSvc = sp.GetRequiredService<CutOffMigrationService>();

            await policySvc.SeedDiCoProBaselineAsync("BR-DEV-2026-001", CancellationToken.None);
            await acctSvc.LoadCoaPresetAsync(CoaPresets.CdaMc202224, CancellationToken.None);
            await treasurySvc.SeedDefaultCashBankAccountsAsync(CancellationToken.None);
            await commercialSvc.SeedDefaultCatalogAsync(CancellationToken.None);

            var cutOffDate = new DateOnly(DateTime.UtcNow.Year, 7, 1);

            // Pilot (10 members) -> Pilot Sign-Off -> Remaining Full Cut-Off prepared by Bookkeeper
            await migrationSvc.ExecutePilotImportAsync(new CutOffImportPayload(
                cutOffDate,
                BuildCsvMembers(1, 10),
                BuildCsvBalances(1, 10),
                "account_code,opening_balance\nCASH_ON_HAND,50000.00\nBANK_GENERAL,250000.00\n"), CancellationToken.None);

            await migrationSvc.SignOffPilotAsync("Dev CLI pilot sign-off verified.", CancellationToken.None);

            // Switch actor to Bookkeeper for Cut-Off preparation (authentic maker-checker split!)
            actorCtx.SetActor(new AuthenticatedActor(bkUserId, "bookkeeper", "Ramon Santos (Dev Bookkeeper)", CooperativeRoles.Bookkeeper, Guid.NewGuid()));
            await migrationSvc.ExecuteFullCutOffImportAsync(new CutOffImportPayload(
                cutOffDate,
                BuildCsvMembers(11, count),
                BuildCsvBalances(11, count),
                string.Empty), CancellationToken.None);

            if (promoteToLive)
            {
                actorCtx.SetActor(new AuthenticatedActor(bhUserId, "branchhead", "Elena Villanueva (Dev Branch Head)", CooperativeRoles.BranchHead, Guid.NewGuid()));
                await migrationSvc.LockOpeningBalancesAsync("BR-DEV-2026-LOCK", "Dev CLI Opening Balance Lock.", CancellationToken.None);
            }
        }

        Console.WriteLine($"Dev seed completed ({count} members, Live={promoteToLive}). Dev credentials: branchhead / bookkeeper / loanofficer / cashier / salesclerk | Password: {devPassword}");
        return await PrintDbStatusAsync(rootServices);
    }

    private static string BuildCsvMembers(int start, int end)
    {
        var sb = new StringBuilder();
        sb.AppendLine("member_code,first_name,middle_name,last_name,membership_type,membership_status,date_joined,municipality,province,contact_number,ncfrs_registered,ncfrs_number,is_coconut_farmer,is_rice_farmer,farm_area_hectares");
        for (var i = start; i <= end; i++)
        {
            sb.AppendLine($"DCP-{i:D4},Member{i},D,Dimiao{i},REGULAR,ACTIVE,2024-02-15,Dimiao,Bohol,0917555{i:D4},true,RSBSA-07-{i:D5},true,false,2.00");
        }

        return sb.ToString();
    }

    private static string BuildCsvBalances(int start, int end)
    {
        var sb = new StringBuilder();
        sb.AppendLine("member_code,cbu_balance,savings_balance,active_loan_no,loan_product_code,loan_remaining_principal,loan_remaining_term_months");
        for (var i = start; i <= end; i++)
        {
            var hasLoan = i % 4 == 0;
            sb.AppendLine($"DCP-{i:D4},1500.00,400.00,{(hasLoan ? $"LN-DEV-{i:D4}" : "")},REGULAR_LOAN,{(hasLoan ? "10000.00" : "0.00")},{(hasLoan ? "6" : "0")}");
        }

        return sb.ToString();
    }

    private static int ParseIntArg(string[] args, string flag, int defaultValue)
    {
        var idx = Array.IndexOf(args, flag);
        return idx >= 0 && idx + 1 < args.Length && int.TryParse(args[idx + 1], out var val) ? val : defaultValue;
    }

    private static async Task<int> QueryScalarIntAsync(IUnitOfWork uow, string sql)
    {
        await using var cmd = uow.Connection.CreateCommand();
        cmd.Transaction = uow.CurrentTransaction;
        cmd.CommandText = sql;
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }
}
