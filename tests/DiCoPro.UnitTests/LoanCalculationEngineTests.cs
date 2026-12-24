using DiCoPro.Modules.Lending.Domain;
using DiCoPro.Modules.PolicyRules.Contracts;
using Xunit;

namespace DiCoPro.UnitTests;

public sealed class LoanCalculationEngineTests
{
    private static readonly LoanProductPolicyPayload DiCoProRegular = new(
        "REGULAR_LOAN", "Regular Member Loan", InterestMethods.FlatAddOn,
        0.02m, 6, 0.03m, 0.005m, 0.00m, 0.01m, 0.03m, 0.02m, 3, 2,
        ["Penalty", "Interest", "Principal", "Other"]);

    [Fact]
    public void StandardSixMonthFlatAddOnLoan_ComputesExactNetProceeds_And_FinalInstallmentCentavoResidual()
    {
        var breakdown = LoanCalculationEngine.ComputeReleaseBreakdown(10_000m, DiCoProRegular);
        Assert.Equal(10_000.00m, breakdown.PrincipalAmount);
        Assert.Equal(300.00m, breakdown.ServiceChargeAmount);
        Assert.Equal(50.00m, breakdown.SavingsRetentionAmount);
        Assert.Equal(0.00m, breakdown.CbuRetentionAmount);
        Assert.Equal(9_650.00m, breakdown.NetProceedsAmount);

        var schedule = LoanCalculationEngine.GenerateSchedule(10_000m, 0.02m, 6, InterestMethods.FlatAddOn, new DateOnly(2026, 7, 1));
        Assert.Equal(6, schedule.Count);
        Assert.Equal(10_000.00m, schedule.Sum(s => s.PrincipalDue));
        Assert.Equal(1_200.00m, schedule.Sum(s => s.InterestDue));
        Assert.Equal(1_666.66m, schedule[0].PrincipalDue);
        Assert.Equal(1_666.70m, schedule[^1].PrincipalDue); // exact +0.04 centavo residual on final installment
    }

    [Fact]
    public void DiminishingBalance_SchedulePrincipalSumsExactlyToContractPrincipal()
    {
        var schedule = LoanCalculationEngine.GenerateSchedule(25_000m, 0.015m, 12, InterestMethods.DiminishingBalance, new DateOnly(2026, 7, 1));
        Assert.Equal(12, schedule.Count);
        Assert.Equal(25_000.00m, schedule.Sum(s => s.PrincipalDue));
        Assert.True(schedule[0].InterestDue > schedule[^1].InterestDue);
    }
}
