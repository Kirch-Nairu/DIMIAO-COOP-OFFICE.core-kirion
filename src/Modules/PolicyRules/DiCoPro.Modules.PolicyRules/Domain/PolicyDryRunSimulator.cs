using System.Text.Json;
using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.PolicyRules.Contracts;

namespace DiCoPro.Modules.PolicyRules.Domain;

public static class PolicyDryRunSimulator
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static string ResolveTier(string policyDomain) => policyDomain switch
    {
        PolicyDomains.ControlledList or PolicyDomains.CatalogPricing => PolicyTiers.Tier1Operational,
        PolicyDomains.LoanProduct
            or PolicyDomains.PostingRule
            or PolicyDomains.ApprovalMatrix
            or PolicyDomains.MigsRule
            or PolicyDomains.OperatingToggles => PolicyTiers.Tier2Financial,
        _ => throw new DomainRuleException("UNKNOWN_POLICY_DOMAIN", $"Unsupported policy domain '{policyDomain}'.")
    };

    public static PolicyDryRunPreviewDto Simulate(string policyDomain, string payloadJson)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            return Invalid(["Policy payload JSON cannot be empty."]);
        }

        if (policyDomain == PolicyDomains.LoanProduct)
        {
            LoanProductPolicyPayload? loan;
            try
            {
                loan = JsonSerializer.Deserialize<LoanProductPolicyPayload>(payloadJson, JsonOptions);
            }
            catch (JsonException ex)
            {
                return Invalid([$"Invalid loan policy JSON: {ex.Message}"]);
            }

            if (loan is null) return Invalid(["Loan policy payload could not be parsed."]);

            if (string.IsNullOrWhiteSpace(loan.ProductCode)) errors.Add("ProductCode is required.");
            if (loan.InterestMethod != InterestMethods.FlatAddOn && loan.InterestMethod != InterestMethods.DiminishingBalance)
                errors.Add("InterestMethod must be FLAT_ADD_ON or DIMINISHING_BALANCE.");
            if (loan.MonthlyInterestRate < 0m || loan.MonthlyInterestRate > 0.25m)
                errors.Add("MonthlyInterestRate must be between 0.00 and 0.25.");
            if (loan.StandardTermMonths < 1 || loan.StandardTermMonths > 120)
                errors.Add("StandardTermMonths must be between 1 and 120.");
            if (loan.ServiceChargeRate < 0m || loan.ServiceChargeRate > 0.20m)
                errors.Add("ServiceChargeRate must be between 0.00 and 0.20.");
            if (loan.SavingsRetentionRate < 0m || loan.SavingsRetentionRate > 0.20m)
                errors.Add("SavingsRetentionRate must be between 0.00 and 0.20.");
            if (loan.CbuRetentionRate < 0m || loan.CbuRetentionRate > 0.20m)
                errors.Add("CbuRetentionRate must be between 0.00 and 0.20.");
            if (loan.ServiceChargeRate + loan.SavingsRetentionRate + loan.CbuRetentionRate >= 1.0m)
                errors.Add("Total origination deductions cannot equal or exceed 100% of principal.");
            if (loan.MaxRestructures < 0 || loan.MaxRestructures > 10)
                errors.Add("MaxRestructures must be between 0 and 10.");

            if (errors.Count > 0) return Invalid(errors);

            var samplePrincipal = Money.Php(10_000m);
            var serviceCharge = samplePrincipal.MultiplyByRate(loan.ServiceChargeRate);
            var savingsRetention = samplePrincipal.MultiplyByRate(loan.SavingsRetentionRate);
            var cbuRetention = samplePrincipal.MultiplyByRate(loan.CbuRetentionRate);
            var netProceeds = samplePrincipal - serviceCharge - savingsRetention - cbuRetention;

            var totalInterest = loan.InterestMethod == InterestMethods.FlatAddOn
                ? Money.Php(samplePrincipal.Amount * loan.MonthlyInterestRate * loan.StandardTermMonths)
                : EstimateDiminishingTotalInterest(samplePrincipal.Amount, loan.MonthlyInterestRate, loan.StandardTermMonths);

            var monthlyAmort = Money.Php((samplePrincipal.Amount + totalInterest.Amount) / loan.StandardTermMonths);

            var lines = new List<DryRunJournalLinePreview>
            {
                new("Loans Receivable - Members", samplePrincipal.Amount, 0m),
                new("Cash / Bank Account (Net Proceeds Released)", 0m, netProceeds.Amount)
            };
            if (serviceCharge.IsPositive)
                lines.Add(new("Loan Service Charge Income", 0m, serviceCharge.Amount));
            if (savingsRetention.IsPositive)
                lines.Add(new("Members' Savings Deposits (Mandatory Retention)", 0m, savingsRetention.Amount));
            if (cbuRetention.IsPositive)
                lines.Add(new("Members' Paid-Up Share Capital (CBU Retention)", 0m, cbuRetention.Amount));

            var totalDr = lines.Sum(l => l.Debit);
            var totalCr = lines.Sum(l => l.Credit);
            if (totalDr != totalCr)
            {
                return Invalid([$"Dry-run journal imbalance: Debits {totalDr:N2} != Credits {totalCr:N2}."]);
            }

            return new PolicyDryRunPreviewDto(
                true,
                [],
                samplePrincipal.Amount,
                serviceCharge.Amount,
                savingsRetention.Amount,
                cbuRetention.Amount,
                netProceeds.Amount,
                monthlyAmort.Amount,
                totalDr,
                totalCr,
                lines);
        }

        // Validate JSON syntax for other policy domains
        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return Invalid(["Policy payload must be a JSON object."]);
            }
        }
        catch (JsonException ex)
        {
            return Invalid([$"Malformed JSON payload: {ex.Message}"]);
        }

        return new PolicyDryRunPreviewDto(
            true,
            [],
            0m,
            0m,
            0m,
            0m,
            0m,
            0m,
            0m,
            0m,
            []);
    }

    private static Money EstimateDiminishingTotalInterest(decimal principal, decimal monthlyRate, int termMonths)
    {
        if (monthlyRate == 0m) return Money.Zero;
        var basePrincipalSlice = decimal.Round(principal / termMonths, 2, MidpointRounding.AwayFromZero);
        var remaining = principal;
        var totalInterest = 0m;
        for (var i = 1; i <= termMonths; i++)
        {
            var interest = decimal.Round(remaining * monthlyRate, 2, MidpointRounding.AwayFromZero);
            totalInterest += interest;
            var principalSlice = i == termMonths ? remaining : Math.Min(remaining, basePrincipalSlice);
            remaining -= principalSlice;
        }

        return Money.Php(totalInterest);
    }

    private static PolicyDryRunPreviewDto Invalid(IReadOnlyList<string> errors) =>
        new(false, errors, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, []);
}
