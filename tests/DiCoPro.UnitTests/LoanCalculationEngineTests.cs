using DiCoPro.BuildingBlocks;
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

    [Fact]
    public void AllocatePayment_RejectsOverpayment_HandlesPennyPartial_AndEnforcesMultiInstallmentWaterfall()
    {
        var inst1Id = Guid.NewGuid();
        var inst2Id = Guid.NewGuid();
        InstallmentAllocationState[] open =
        [
            new(inst1Id, 1, new DateOnly(2026, 8, 1), UnpaidPenalty: 25.00m, UnpaidInterest: 200.00m, UnpaidPrincipal: 1_666.66m),
            new(inst2Id, 2, new DateOnly(2026, 9, 1), UnpaidPenalty: 10.00m, UnpaidInterest: 200.00m, UnpaidPrincipal: 1_666.66m)
        ];

        // 1. Overpayment strictly rejected
        var overEx = Assert.Throws<DomainRuleException>(() =>
            LoanCalculationEngine.AllocatePayment(3_768.33m, open, DiCoProRegular.PaymentAllocationOrder));
        Assert.Equal("OVERPAYMENT_NOT_ALLOWED", overEx.Code);

        // 2. Single-centavo partial payment hits Penalty bucket first on oldest installment only
        var penny = LoanCalculationEngine.AllocatePayment(0.01m, open, DiCoProRegular.PaymentAllocationOrder);
        Assert.Equal(0.01m, penny.TotalPenaltyAllocated);
        Assert.Equal(0.00m, penny.TotalInterestAllocated);
        Assert.Equal(0.00m, penny.TotalPrincipalAllocated);
        var pennySlice = Assert.Single(penny.Slices);
        Assert.Equal(inst1Id, pennySlice.InstallmentId);

        // 3. Multi-installment waterfall clears Installment #1 completely (1,891.66) before touching Installment #2 (210.00 -> 10 pen + 200 int)
        var multi = LoanCalculationEngine.AllocatePayment(2_101.66m, open, DiCoProRegular.PaymentAllocationOrder);
        Assert.Equal(35.00m, multi.TotalPenaltyAllocated);
        Assert.Equal(400.00m, multi.TotalInterestAllocated);
        Assert.Equal(1_666.66m, multi.TotalPrincipalAllocated);
        Assert.Equal(2, multi.Slices.Count);

        Assert.Equal(inst1Id, multi.Slices[0].InstallmentId);
        Assert.Equal(25.00m, multi.Slices[0].PenaltyPaid);
        Assert.Equal(200.00m, multi.Slices[0].InterestPaid);
        Assert.Equal(1_666.66m, multi.Slices[0].PrincipalPaid);

        Assert.Equal(inst2Id, multi.Slices[1].InstallmentId);
        Assert.Equal(10.00m, multi.Slices[1].PenaltyPaid);
        Assert.Equal(200.00m, multi.Slices[1].InterestPaid);
        Assert.Equal(0.00m, multi.Slices[1].PrincipalPaid);
    }
}
