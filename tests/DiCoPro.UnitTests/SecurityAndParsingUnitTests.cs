using System.Text;
using System.Text.Json;
using DiCoPro.BuildingBlocks;
using DiCoPro.Host.Infrastructure;
using DiCoPro.Host.Operations;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.Lending.Domain;
using DiCoPro.Modules.PlatformTenancy.Domain;
using DiCoPro.Modules.PolicyRules.Contracts;
using DiCoPro.Modules.PolicyRules.Domain;
using Xunit;

namespace DiCoPro.UnitTests;

public sealed class SecurityAndParsingUnitTests
{
    [Fact]
    public void TotpAuthenticator_MatchesRfc6238TestVector_SupportsDriftWindow_AndBlocksReplay()
    {
        // RFC 6238 SHA-1 test secret: ASCII "12345678901234567890"
        var rfcSecret = TotpAuthenticator.ToBase32(Encoding.ASCII.GetBytes("12345678901234567890"));
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", rfcSecret);

        // RFC 6238 Appendix B: T = 59s -> 8-digit 94287082 -> 6-digit 287082
        var ts = DateTimeOffset.FromUnixTimeSeconds(59);
        Assert.Equal("287082", TotpAuthenticator.ComputeCode(rfcSecret, ts));

        // Verify exact match and single-use replay rejection
        Assert.True(TotpAuthenticator.TryVerifyCode(rfcSecret, "287082", ts, lastUsedStep: null, out var matchedStep));
        Assert.Equal(1L, matchedStep);
        Assert.False(TotpAuthenticator.TryVerifyCode(rfcSecret, "287082", ts, lastUsedStep: matchedStep, out _));

        // Verify ±1 step drift tolerance (30 seconds later, code from previous step still valid if unused)
        Assert.True(TotpAuthenticator.TryVerifyCode(rfcSecret, "287082", ts.AddSeconds(30), lastUsedStep: null, out var driftedStep));
        Assert.Equal(1L, driftedStep);

        // Verify otpauth URI and recovery code generation
        var uri = TotpAuthenticator.BuildOtpAuthUri("DiCoPro MPC", "branchhead", rfcSecret);
        Assert.StartsWith("otpauth://totp/", uri, StringComparison.Ordinal);
        Assert.Contains($"secret={rfcSecret}", uri, StringComparison.Ordinal);

        var recovery = TotpAuthenticator.GenerateRecoveryCodes(8);
        Assert.Equal(8, recovery.Count);
        Assert.Equal(8, recovery.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void CutOffMigrationCsvParser_HandlesQuotedCommasEscapedQuotesAndEmptyFields()
    {
        var row = "\"DCP-0001\",\"Dela Cruz, Jr.\",\"\"\"Junior\"\"\",\"Poblacion, Dimiao, Bohol\",";
        var cols = CutOffMigrationService.ParseRfc4180CsvRow(row);

        Assert.Equal(5, cols.Count);
        Assert.Equal("DCP-0001", cols[0]);
        Assert.Equal("Dela Cruz, Jr.", cols[1]);
        Assert.Equal("\"Junior\"", cols[2]);
        Assert.Equal("Poblacion, Dimiao, Bohol", cols[3]);
        Assert.Equal(string.Empty, cols[4]);
    }

    [Fact]
    public void DotEnvLoader_LoadsExplicitFileWithoutOverwritingExistingOsEnvVar()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"dicopro-dotenv-test-{Guid.NewGuid():N}.env");
        const string newVar = "DICOPRO_TEST_DOTENV_NEW_VAR";
        const string existingVar = "DICOPRO_TEST_DOTENV_EXISTING_VAR";
        try
        {
            File.WriteAllText(tempFile, $"{newVar}=\"loaded-from-file\"\n{existingVar}=from-file\n");
            Environment.SetEnvironmentVariable(newVar, null);
            Environment.SetEnvironmentVariable(existingVar, "from-os");

            var loadedPath = DotEnvLoader.LoadIfPresent(tempFile);
            Assert.Equal(tempFile, loadedPath);
            Assert.Equal("loaded-from-file", Environment.GetEnvironmentVariable(newVar));
            Assert.Equal("from-os", Environment.GetEnvironmentVariable(existingVar));
        }
        finally
        {
            Environment.SetEnvironmentVariable(newVar, null);
            Environment.SetEnvironmentVariable(existingVar, null);
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void DotEnvLoader_LoadsMissingVariables_WithoutOverridingExistingEnvironmentValues()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"dicopro-dotenv-test-{Guid.NewGuid():N}.env");
        var keyLoaded = $"DICOPRO_TEST_LOADED_{Guid.NewGuid():N}";
        var keyExisting = $"DICOPRO_TEST_EXISTING_{Guid.NewGuid():N}";

        try
        {
            Environment.SetEnvironmentVariable(keyExisting, "PRESERVED_VALUE");
            File.WriteAllText(tempFile, $"""
                # Comment line
                {keyLoaded}="quoted_secret_value"
                {keyExisting}=SHOULD_NOT_OVERRIDE
                """);

            var loadedFrom = DotEnvLoader.LoadIfPresent(tempFile);
            Assert.Equal(tempFile, loadedFrom);
            Assert.Equal("quoted_secret_value", Environment.GetEnvironmentVariable(keyLoaded));
            Assert.Equal("PRESERVED_VALUE", Environment.GetEnvironmentVariable(keyExisting));
        }
        finally
        {
            Environment.SetEnvironmentVariable(keyLoaded, null);
            Environment.SetEnvironmentVariable(keyExisting, null);
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void LoanCalculationEngine_RejectsUnknownInterestMethod_AndMatchesPolicyDryRunDiminishingAnnuity()
    {
        Assert.Throws<DomainRuleException>(() =>
            LoanCalculationEngine.GenerateSchedule(10_000m, 0.02m, 6, "UNSUPPORTED_METHOD", new DateOnly(2026, 7, 1)));

        var diminishingPayload = new LoanProductPolicyPayload(
            "DIMINISHING_LOAN", "Diminishing Balance Loan", InterestMethods.DiminishingBalance,
            0.015m, 12, 0.03m, 0.005m, 0.01m, 0.01m, 0.03m, 0.02m, 3, 2,
            ["Penalty", "Interest", "Principal", "Other"]);

        var json = JsonSerializer.Serialize(diminishingPayload, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var preview = PolicyDryRunSimulator.Simulate(PolicyDomains.LoanProduct, json);
        Assert.True(preview.IsValid, string.Join("; ", preview.Errors));

        var actualSchedule = LoanCalculationEngine.GenerateSchedule(
            10_000m, diminishingPayload.MonthlyInterestRate, diminishingPayload.StandardTermMonths,
            InterestMethods.DiminishingBalance, new DateOnly(2026, 7, 1));

        // First installment payment in PolicyDryRunSimulator must match LoanCalculationEngine to the exact centavo!
        var actualFirstInstallment = actualSchedule[0].PrincipalDue + actualSchedule[0].InterestDue;
        Assert.Equal(actualFirstInstallment, preview.SampleMonthlyAmortization);
        Assert.Equal(100.00m, preview.SampleCbuRetention);

        // Missing COA role must fail dry-run validation
        var missingCoaPreview = PolicyDryRunSimulator.Simulate(
            PolicyDomains.LoanProduct,
            json,
            activeCoaSystemRoles: new HashSet<string> { SystemAccountRoles.CashOnHand });
        Assert.False(missingCoaPreview.IsValid);
        Assert.Contains(missingCoaPreview.Errors, e => e.Contains(SystemAccountRoles.LoansReceivable, StringComparison.Ordinal));

        // PostingRule dry-run must reject unmapped COA system roles and accept mapped ones
        var activeRoles = new HashSet<string> { SystemAccountRoles.CashOnHand, SystemAccountRoles.OtherOperatingIncome };
        var badPostingRule = PolicyDryRunSimulator.Simulate(
            PolicyDomains.PostingRule,
            """{"debitRole":"CASH_ON_HAND","creditRole":"NONEXISTENT_GL_ROLE"}""",
            activeCoaSystemRoles: activeRoles);
        Assert.False(badPostingRule.IsValid);
        Assert.Contains(badPostingRule.Errors, e => e.Contains("NONEXISTENT_GL_ROLE", StringComparison.Ordinal));

        var goodPostingRule = PolicyDryRunSimulator.Simulate(
            PolicyDomains.PostingRule,
            """{"debitRole":"CASH_ON_HAND","creditRole":"OTHER_OPERATING_INCOME"}""",
            activeCoaSystemRoles: activeRoles);
        Assert.True(goodPostingRule.IsValid);
    }
}
