using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.PolicyRules.Contracts;

namespace DiCoPro.Modules.Lending.Domain;

public sealed record ReleaseBreakdown(
    decimal PrincipalAmount,
    decimal ServiceChargeAmount,
    decimal SavingsRetentionAmount,
    decimal CbuRetentionAmount,
    decimal NetProceedsAmount);

public sealed record ScheduledInstallment(
    int InstallmentNo,
    DateOnly DueDate,
    decimal PrincipalDue,
    decimal InterestDue);

public sealed record InstallmentAllocationState(
    Guid InstallmentId,
    int InstallmentNo,
    DateOnly DueDate,
    decimal UnpaidPenalty,
    decimal UnpaidInterest,
    decimal UnpaidPrincipal);

public sealed record InstallmentPaymentSlice(
    Guid InstallmentId,
    decimal PenaltyPaid,
    decimal InterestPaid,
    decimal PrincipalPaid);

public sealed record PaymentAllocationResult(
    decimal TotalPenaltyAllocated,
    decimal TotalInterestAllocated,
    decimal TotalPrincipalAllocated,
    IReadOnlyList<InstallmentPaymentSlice> Slices);

public static class LoanCalculationEngine
{
    public static ReleaseBreakdown ComputeReleaseBreakdown(decimal principalAmount, LoanProductPolicyPayload policy)
    {
        var principal = Money.Php(principalAmount);
        if (principal.Amount <= 0m)
        {
            throw new DomainRuleException("INVALID_LOAN_PRINCIPAL", "Loan principal must be greater than zero.");
        }

        var sc = principal.MultiplyByRate(policy.ServiceChargeRate);
        var sav = principal.MultiplyByRate(policy.SavingsRetentionRate);
        var cbu = principal.MultiplyByRate(policy.CbuRetentionRate);
        var net = principal - sc - sav - cbu;

        if (net.Amount <= 0m)
        {
            throw new DomainRuleException(
                "NON_POSITIVE_NET_PROCEEDS",
                $"Net loan proceeds ({net.Amount:N2}) must be positive after deductions.");
        }

        return new ReleaseBreakdown(principal.Amount, sc.Amount, sav.Amount, cbu.Amount, net.Amount);
    }

    public static IReadOnlyList<ScheduledInstallment> GenerateSchedule(
        decimal principalAmount,
        decimal monthlyInterestRate,
        int termMonths,
        string interestMethod,
        DateOnly startDate)
    {
        var principal = Money.Php(principalAmount).Amount;
        if (principal <= 0m)
        {
            throw new DomainRuleException("INVALID_LOAN_PRINCIPAL", "Schedule principal must be positive.");
        }

        if (termMonths < 1 || termMonths > 120)
        {
            throw new DomainRuleException("INVALID_LOAN_TERM", "Loan term must be between 1 and 120 months.");
        }

        if (monthlyInterestRate < 0m)
        {
            throw new DomainRuleException("INVALID_INTEREST_RATE", "Monthly interest rate cannot be negative.");
        }

        return interestMethod switch
        {
            InterestMethods.DiminishingBalance => GenerateDiminishingSchedule(principal, monthlyInterestRate, termMonths, startDate),
            InterestMethods.FlatAddOn => GenerateFlatAddOnSchedule(principal, monthlyInterestRate, termMonths, startDate),
            _ => throw new DomainRuleException("INVALID_INTEREST_METHOD", $"Unsupported interest method '{interestMethod}'.")
        };
    }

    private static IReadOnlyList<ScheduledInstallment> GenerateFlatAddOnSchedule(
        decimal principal,
        decimal monthlyInterestRate,
        int termMonths,
        DateOnly startDate)
    {
        // Exact centavo slicing with residual absorbed on the final installment so SUM(principal_due) == principal to 0.00!
        var basePrincipalSlice = decimal.Round(principal / termMonths, 2, MidpointRounding.ToZero);
        var monthlyInterest = Money.Php(principal).MultiplyByRate(monthlyInterestRate).Amount;

        var rows = new List<ScheduledInstallment>(termMonths);
        var principalAllocated = 0m;

        for (var i = 1; i <= termMonths; i++)
        {
            var isLast = i == termMonths;
            var principalDue = isLast ? principal - principalAllocated : basePrincipalSlice;
            principalAllocated += principalDue;

            rows.Add(new ScheduledInstallment(
                i,
                startDate.AddMonths(i),
                principalDue,
                monthlyInterest));
        }

        return rows;
    }

    private static IReadOnlyList<ScheduledInstallment> GenerateDiminishingSchedule(
        decimal principal,
        decimal monthlyInterestRate,
        int termMonths,
        DateOnly startDate)
    {
        var rows = new List<ScheduledInstallment>(termMonths);
        var remaining = principal;

        decimal monthlyPayment;
        if (monthlyInterestRate == 0m)
        {
            monthlyPayment = decimal.Round(principal / termMonths, 2, MidpointRounding.AwayFromZero);
        }
        else
        {
            var factor = DecimalPow(1m + monthlyInterestRate, termMonths);
            monthlyPayment = decimal.Round(principal * (monthlyInterestRate * factor) / (factor - 1m), 2, MidpointRounding.AwayFromZero);
        }

        for (var i = 1; i <= termMonths; i++)
        {
            var isLast = i == termMonths;
            var interestDue = decimal.Round(remaining * monthlyInterestRate, 2, MidpointRounding.AwayFromZero);
            decimal principalDue;

            if (isLast)
            {
                principalDue = remaining;
            }
            else
            {
                principalDue = monthlyPayment - interestDue;
                if (principalDue < 0m) principalDue = 0m;
                if (principalDue > remaining) principalDue = remaining;
            }

            remaining -= principalDue;
            rows.Add(new ScheduledInstallment(i, startDate.AddMonths(i), principalDue, interestDue));
        }

        return rows;
    }

    private static decimal DecimalPow(decimal value, int exponent)
    {
        var result = 1m;
        for (var i = 0; i < exponent; i++)
        {
            result *= value;
        }

        return result;
    }

    public static PaymentAllocationResult AllocatePayment(
        decimal paymentAmount,
        IReadOnlyList<InstallmentAllocationState> openInstallments,
        IReadOnlyList<string> allocationOrder)
    {
        var remainingCash = Money.Php(paymentAmount).Amount;
        if (remainingCash <= 0m)
        {
            throw new DomainRuleException("INVALID_PAYMENT_AMOUNT", "Loan payment amount must be positive.");
        }

        var totalOutstanding = openInstallments.Sum(i => i.UnpaidPenalty + i.UnpaidInterest + i.UnpaidPrincipal);
        if (totalOutstanding <= 0m)
        {
            throw new DomainRuleException("LOAN_ALREADY_SETTLED", "This loan has no remaining unpaid obligations.");
        }

        if (remainingCash > totalOutstanding)
        {
            throw new DomainRuleException(
                "OVERPAYMENT_NOT_ALLOWED",
                $"Payment amount {remainingCash:N2} exceeds total remaining loan obligation {totalOutstanding:N2}.");
        }

        var order = allocationOrder.Count > 0
            ? allocationOrder
            : ["Penalty", "Interest", "Principal", "Other"];

        var ordered = openInstallments
            .OrderBy(i => i.DueDate)
            .ThenBy(i => i.InstallmentNo)
            .Select(i => new MutableInstallment(i.InstallmentId, i.UnpaidPenalty, i.UnpaidInterest, i.UnpaidPrincipal))
            .ToList();

        // Apply payment chronologically installment-by-installment, enforcing the policy bucket waterfall
        // (e.g., Penalty -> Interest -> Principal) within each installment so future unearned interest
        // is never collected ahead of the current installment's principal.
        foreach (var inst in ordered)
        {
            if (remainingCash <= 0m) break;
            foreach (var bucket in order)
            {
                if (remainingCash <= 0m) break;
                var key = bucket.Trim().ToUpperInvariant();
                switch (key)
                {
                    case "PENALTY":
                        if (inst.UnpaidPenalty > 0m)
                        {
                            var pay = Math.Min(remainingCash, inst.UnpaidPenalty);
                            inst.PenaltyPaid += pay;
                            inst.UnpaidPenalty -= pay;
                            remainingCash -= pay;
                        }
                        break;
                    case "INTEREST":
                        if (inst.UnpaidInterest > 0m)
                        {
                            var pay = Math.Min(remainingCash, inst.UnpaidInterest);
                            inst.InterestPaid += pay;
                            inst.UnpaidInterest -= pay;
                            remainingCash -= pay;
                        }
                        break;
                    case "PRINCIPAL":
                        if (inst.UnpaidPrincipal > 0m)
                        {
                            var pay = Math.Min(remainingCash, inst.UnpaidPrincipal);
                            inst.PrincipalPaid += pay;
                            inst.UnpaidPrincipal -= pay;
                            remainingCash -= pay;
                        }
                        break;
                }
            }
        }

        var slices = ordered
            .Where(i => i.PenaltyPaid > 0m || i.InterestPaid > 0m || i.PrincipalPaid > 0m)
            .Select(i => new InstallmentPaymentSlice(i.InstallmentId, i.PenaltyPaid, i.InterestPaid, i.PrincipalPaid))
            .ToList();

        return new PaymentAllocationResult(
            slices.Sum(s => s.PenaltyPaid),
            slices.Sum(s => s.InterestPaid),
            slices.Sum(s => s.PrincipalPaid),
            slices);
    }

    private sealed class MutableInstallment(Guid id, decimal pen, decimal intr, decimal prin)
    {
        public Guid InstallmentId { get; } = id;
        public decimal UnpaidPenalty { get; set; } = pen;
        public decimal UnpaidInterest { get; set; } = intr;
        public decimal UnpaidPrincipal { get; set; } = prin;
        public decimal PenaltyPaid { get; set; }
        public decimal InterestPaid { get; set; }
        public decimal PrincipalPaid { get; set; }
    }
}
