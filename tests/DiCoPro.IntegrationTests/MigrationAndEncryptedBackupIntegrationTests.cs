using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using DiCoPro.BuildingBlocks;
using DiCoPro.Host.Operations;
using DiCoPro.IntegrationTests.Infrastructure;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.PlatformTenancy.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace DiCoPro.IntegrationTests;

[Collection("Postgres")]
public sealed class MigrationAndEncryptedBackupIntegrationTests(DisposablePostgresFixture pg)
{
    [Fact]
    public async Task HybridMigration_773Members_PilotGate_OpeningBalanceLock_And_RealAes256GcmPgDumpRestoreDrill()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("mig");
        await using var factory = TestHostFactory.Create(db);
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var bkClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_mig",
            fullName = "Branch Head",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_mig", password = "StrongPassword123!" });
        await TestHostFactory.CreateAndActivateStaffAsync(bhClient, bkClient, "bk_mig", "Bookkeeper", "BookkeeperPassword123!", CooperativeRoles.Bookkeeper);

        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostAsJsonAsync("/api/v1/policies/seed-baseline", new { boardResolutionRef = "BR-2026-001" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostAsJsonAsync("/api/v1/accounting/coa/load-preset", new { presetName = CoaPresets.CdaMc202224 })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostAsync("/api/v1/treasury/accounts/seed-defaults", null)).StatusCode);

        // 1. Download standardized CSV templates
        var tplCsv = await bhClient.GetStringAsync("/api/v1/migration/templates/members");
        Assert.Contains("member_code,first_name", tplCsv);

        // 2. Column-shift / malformed CSV caught cleanly by strict validator
        var badValidate = await (await bhClient.PostAsJsonAsync("/api/v1/migration/validate", new
        {
            cutOffDate = "2026-07-01",
            membersCsv = "member_code,first_name,middle_name,last_name,membership_type,membership_status,date_joined,municipality,province,contact_number,ncfrs_registered,ncfrs_number,is_coconut_farmer,is_rice_farmer,farm_area_hectares\n" +
                         "DCP-BAD-1,ShiftedColumnOnly",
            openingBalancesCsv = "member_code,cbu_balance,savings_balance,active_loan_no,loan_product_code,loan_remaining_principal,loan_remaining_term_months\n" +
                                 "DCP-BAD-1,NOT_A_NUMBER,50.00,,,,",
            cashBankCsv = "account_code,opening_balance\nCASH_ON_HAND,1000.00"
        })).Content.ReadFromJsonAsync<MigrationDryRunPreviewDto>();
        Assert.False(badValidate!.IsValid);
        Assert.True(badValidate.Errors.Count >= 2);

        // 3. Full cut-off blocked before mandatory 10-20 member Pilot Sign-Off!
        var prematureFull = await bhClient.PostAsJsonAsync("/api/v1/migration/cutoff-import", new
        {
            cutOffDate = "2026-07-01",
            membersCsv = BuildMembersCsv(1, 5),
            openingBalancesCsv = BuildBalancesCsv(1, 5),
            cashBankCsv = "account_code,opening_balance\nCASH_ON_HAND,1000.00"
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, prematureFull.StatusCode);

        // 4. Mandatory 15-member Pilot Import (DCP-0001..DCP-0015) -> Pilot Sign-Off
        var pilotResp = await bhClient.PostAsJsonAsync("/api/v1/migration/pilot-import", new
        {
            cutOffDate = "2026-07-01",
            membersCsv = BuildMembersCsv(1, 15),
            openingBalancesCsv = BuildBalancesCsv(1, 15),
            cashBankCsv = "account_code,opening_balance\nCASH_ON_HAND,15000.00\nBANK_GENERAL,45000.00"
        });
        Assert.Equal(HttpStatusCode.Created, pilotResp.StatusCode);
        var pilotResult = await pilotResp.Content.ReadFromJsonAsync<MigrationImportResultDto>();
        Assert.Equal(15, pilotResult!.MembersImported);
        Assert.Equal(OnboardingStates.Step6aPilotImport, pilotResult.OnboardingState);
        Assert.True(pilotResult.ParityReport.TrialBalanceBalanced);
        Assert.True(pilotResult.ParityReport.AllSubledgersReconciled);

        var signOffResp = await bhClient.PostAsJsonAsync("/api/v1/migration/pilot-signoff", new
        {
            notes = "Verified all 15 pilot member CBU, Savings, and Loan balances against physical passbooks."
        });
        Assert.Equal(HttpStatusCode.OK, signOffResp.StatusCode);

        // 5. Full Cut-Off Import prepared by Bookkeeper (enforcing dual sign-off on Opening Balance Lock!)
        var fullResp = await bkClient.PostAsJsonAsync("/api/v1/migration/cutoff-import", new
        {
            cutOffDate = "2026-07-01",
            membersCsv = BuildMembersCsv(16, 773),
            openingBalancesCsv = BuildBalancesCsv(16, 773),
            cashBankCsv = "account_code,opening_balance\nCASH_ON_HAND,100000.00\nBANK_GENERAL,500000.00"
        });
        Assert.Equal(HttpStatusCode.Created, fullResp.StatusCode);
        var fullResult = await fullResp.Content.ReadFromJsonAsync<MigrationImportResultDto>();
        Assert.Equal(758, fullResult!.MembersImported);
        Assert.Equal(OnboardingStates.Step6cParityLock, fullResult.OnboardingState);
        Assert.True(fullResult.ParityReport.TrialBalanceBalanced);
        Assert.Equal(0.00m, fullResult.ParityReport.TrialBalanceDifference);
        Assert.True(fullResult.ParityReport.AllSubledgersReconciled);

        // 6. Opening Balance Lock Hard Gate -> LIVE_OPERATIONS
        var lockResp = await bhClient.PostAsJsonAsync("/api/v1/migration/lock-opening-balances", new
        {
            boardResolutionRef = "BR-2026-CUTOFF-LOCK",
            remarks = "773-member DiCoPro MPC cut-off locked with 0.00 variance across TB and all 5 subledgers."
        });
        Assert.Equal(HttpStatusCode.OK, lockResp.StatusCode);
        var officeAfterLock = await bhClient.GetFromJsonAsync<OfficeProfileDto>("/api/v1/platform/office");
        Assert.Equal(OnboardingStates.LiveOperations, officeAfterLock!.OnboardingState);

        // 7. Real AES-256-GCM Encrypted pg_dump Backup + Tamper Detection + Real pg_restore Drill into Temp PG 16 DB!
        var tempBackupDir = Path.Combine(Path.GetTempPath(), $"dicopro-bkp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempBackupDir);
        try
        {
            var runBackupResp = await bhClient.PostAsJsonAsync("/api/v1/ops/backups/run", new
            {
                outputDirectory = tempBackupDir,
                passphrase = "TestBackupSecretPassphrase2026!"
            });
            Assert.Equal(HttpStatusCode.Created, runBackupResp.StatusCode);
            var backupResult = await runBackupResp.Content.ReadFromJsonAsync<EncryptedBackupResultDto>();
            Assert.NotNull(backupResult);
            Assert.True(File.Exists(backupResult.BackupFilePath));
            Assert.True(File.Exists(backupResult.Sha256FilePath));

            // Verify wrong passphrase fails AES-256-GCM decryption cleanly
            var rawEnc = await File.ReadAllBytesAsync(backupResult.BackupFilePath);
            Assert.ThrowsAny<CryptographicException>(() => EncryptedBackupService.DecryptAes256Gcm(rawEnc, "WrongPassphrase!"));

            // Execute full restore drill into disposable PostgreSQL 16 DB -> verifies TB == 0.00 AND all 773 members restored!
            var verifyResp = await bhClient.PostAsJsonAsync("/api/v1/ops/backups/verify", new
            {
                backupFilePath = backupResult.BackupFilePath,
                passphrase = "TestBackupSecretPassphrase2026!"
            });
            Assert.Equal(HttpStatusCode.OK, verifyResp.StatusCode);
            var drill = await verifyResp.Content.ReadFromJsonAsync<BackupRestoreDrillResultDto>();
            Assert.NotNull(drill);
            Assert.True(drill.Verified);
            Assert.Equal(0.00m, drill.RestoredTrialBalanceDiff);
            Assert.Equal(773, drill.RestoredMemberCount);
        }
        finally
        {
            try { Directory.Delete(tempBackupDir, recursive: true); } catch { }
        }
    }

    private static string BuildMembersCsv(int startIndex, int endIndex)
    {
        var sb = new StringBuilder();
        sb.AppendLine("member_code,first_name,middle_name,last_name,membership_type,membership_status,date_joined,municipality,province,contact_number,ncfrs_registered,ncfrs_number,is_coconut_farmer,is_rice_farmer,farm_area_hectares");
        for (var i = startIndex; i <= endIndex; i++)
        {
            sb.AppendLine($"DCP-{i:D4},Member{i},M,Surname{i},REGULAR,ACTIVE,2024-01-15,Dimiao,Bohol,0917000{i:D4},true,RSBSA-07-{i:D5},true,false,1.50");
        }

        return sb.ToString();
    }

    private static string BuildBalancesCsv(int startIndex, int endIndex)
    {
        var sb = new StringBuilder();
        sb.AppendLine("member_code,cbu_balance,savings_balance,active_loan_no,loan_product_code,loan_remaining_principal,loan_remaining_term_months");
        for (var i = startIndex; i <= endIndex; i++)
        {
            var hasLoan = i % 10 == 0;
            var loanNo = hasLoan ? $"LN-CUT-{i:D4}" : string.Empty;
            var loanPrin = hasLoan ? "5000.00" : "0.00";
            var loanTerm = hasLoan ? "4" : "0";
            sb.AppendLine($"DCP-{i:D4},1200.00,300.00,{loanNo},REGULAR_LOAN,{loanPrin},{loanTerm}");
        }

        return sb.ToString();
    }
}
