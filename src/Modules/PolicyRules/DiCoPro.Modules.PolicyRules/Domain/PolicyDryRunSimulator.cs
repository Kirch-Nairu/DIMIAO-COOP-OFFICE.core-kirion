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

    public static PolicyDryRunPreviewDto Simulate(
        string policyDomain,
        string payloadJson,
        IReadOnlySet<string>? activeCoaSystemRoles = null)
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
            if (loan.MonthlyPenaltyRate < 0m || loan.MonthlyPenaltyRate > 0.25m)
                errors.Add("MonthlyPenaltyRate must be between 0.00 and 0.25.");
            if (loan.MaturityDefaultPenaltyRate < 0m || loan.MaturityDefaultPenaltyRate > 0.25m)
                errors.Add("MaturityDefaultPenaltyRate must be between 0.00 and 0.25.");
            if (loan.RestructureMonthlyInterestRate < 0m || loan.RestructureMonthlyInterestRate > 0.25m)
                errors.Add("RestructureMonthlyInterestRate must be between 0.00 and 0.25.");
            if (loan.RestructureTermMonths < 1 || loan.RestructureTermMonths > 120)
                errors.Add("RestructureTermMonths must be between 1 and 120.");
            if (loan.MaxRestructures < 0 || loan.MaxRestructures > 10)
                errors.Add("MaxRestructures must be between 0 and 10.");
            if (loan.GracePeriodDays < 0 || loan.GracePeriodDays > 90)
                errors.Add("GracePeriodDays must be between 0 and 90.");
            if (!string.IsNullOrWhiteSpace(loan.MaturityPenaltyBase) &&
                loan.MaturityPenaltyBase is not (MaturityPenaltyBases.PerOverdueInstallment or MaturityPenaltyBases.TotalRemainingBalance))
                errors.Add("MaturityPenaltyBase must be PER_OVERDUE_INSTALLMENT or TOTAL_REMAINING_BALANCE.");
            if (!string.IsNullOrWhiteSpace(loan.MaturityPenaltyFrequency) &&
                loan.MaturityPenaltyFrequency is not (MaturityPenaltyFrequencies.Monthly or MaturityPenaltyFrequencies.OneTime))
                errors.Add("MaturityPenaltyFrequency must be MONTHLY or ONE_TIME.");
            if (!string.IsNullOrWhiteSpace(loan.EarlyPayoffMode) &&
                loan.EarlyPayoffMode is not (EarlyPayoffModes.FullScheduledInterest or EarlyPayoffModes.ProratedUnearnedRebate))
                errors.Add("EarlyPayoffMode must be FULL_SCHEDULED_INTEREST or PRORATED_UNEARNED_REBATE.");
            if (loan.MaxConcurrentActiveLoans < 0 || loan.MaxConcurrentActiveLoans > 20)
                errors.Add("MaxConcurrentActiveLoans must be between 0 (unlimited) and 20.");
            if (loan.MaxLoanToCbuMultiple < 0m || loan.MaxLoanToCbuMultiple > 50m)
                errors.Add("MaxLoanToCbuMultiple must be between 0 (unlimited) and 50.");
            if (!string.IsNullOrWhiteSpace(loan.UnderwritingGateMode) &&
                loan.UnderwritingGateMode is not (UnderwritingGateModes.Warn or UnderwritingGateModes.HardBlock))
                errors.Add("UnderwritingGateMode must be WARN or HARD_BLOCK.");
            if (!string.IsNullOrWhiteSpace(loan.SavingsRetentionHoldMode) &&
                loan.SavingsRetentionHoldMode is not (SavingsRetentionHoldModes.WithdrawableAnytime or SavingsRetentionHoldModes.HoldUntilLoanPaidOff))
                errors.Add("SavingsRetentionHoldMode must be WITHDRAWABLE_ANYTIME or HOLD_UNTIL_LOAN_PAID_OFF.");
            if (loan.AllowedRestructureArrearsModes is { Count: > 0 })
            {
                foreach (var mode in loan.AllowedRestructureArrearsModes)
                {
                    if (mode is not (RestructureArrearsModes.CashFirstOnly or RestructureArrearsModes.DualWaiver or RestructureArrearsModes.Capitalize))
                    {
                        errors.Add($"Unsupported AllowedRestructureArrearsMode '{mode}'.");
                    }
                }
            }

            var allocKeys = (loan.PaymentAllocationOrder ?? [])
                .Select(k => k.Trim().ToUpperInvariant())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!allocKeys.Contains("PENALTY") || !allocKeys.Contains("INTEREST") || !allocKeys.Contains("PRINCIPAL"))
            {
                errors.Add("PaymentAllocationOrder must include Penalty, Interest, and Principal.");
            }

            if (activeCoaSystemRoles is { Count: > 0 })
            {
                var requiredRoles = new List<string> { "LOANS_RECEIVABLE", "INTEREST_INCOME_LOANS", "PENALTY_INCOME" };
                if (loan.ServiceChargeRate > 0m) requiredRoles.Add("LOAN_SERVICE_FEE_INCOME");
                if (loan.SavingsRetentionRate > 0m) requiredRoles.Add("MEMBERS_SAVINGS");
                if (loan.CbuRetentionRate > 0m) requiredRoles.Add("MEMBERS_SHARE_CAPITAL");

                foreach (var reqRole in requiredRoles)
                {
                    if (!activeCoaSystemRoles.Contains(reqRole))
                    {
                        errors.Add($"Active Chart of Accounts is missing required system account role '{reqRole}'.");
                    }
                }
            }

            if (errors.Count > 0) return Invalid(errors);

            var samplePrincipal = Money.Php(10_000m);
            var serviceCharge = samplePrincipal.MultiplyByRate(loan.ServiceChargeRate);
            var savingsRetention = samplePrincipal.MultiplyByRate(loan.SavingsRetentionRate);
            var cbuRetention = samplePrincipal.MultiplyByRate(loan.CbuRetentionRate);
            var netProceeds = samplePrincipal - serviceCharge - savingsRetention - cbuRetention;

            decimal monthlyAmort;
            if (loan.InterestMethod == InterestMethods.FlatAddOn)
            {
                var totalInterest = Money.Php(samplePrincipal.Amount * loan.MonthlyInterestRate * loan.StandardTermMonths);
                monthlyAmort = Money.Php((samplePrincipal.Amount + totalInterest.Amount) / loan.StandardTermMonths).Amount;
            }
            else
            {
                monthlyAmort = ComputeDiminishingLevelPayment(samplePrincipal.Amount, loan.MonthlyInterestRate, loan.StandardTermMonths);
            }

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
                monthlyAmort,
                totalDr,
                totalCr,
                lines);
        }

        if (policyDomain == PolicyDomains.PostingRule)
        {
            try
            {
                using var doc = JsonDocument.Parse(payloadJson);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return Invalid(["PostingRule payload must be a JSON object."]);
                }

                if (!doc.RootElement.TryGetProperty("debitRole", out var drRole) || string.IsNullOrWhiteSpace(drRole.GetString()))
                    errors.Add("PostingRule requires non-empty 'debitRole'.");
                if (!doc.RootElement.TryGetProperty("creditRole", out var crRole) || string.IsNullOrWhiteSpace(crRole.GetString()))
                    errors.Add("PostingRule requires non-empty 'creditRole'.");

                if (errors.Count == 0 && activeCoaSystemRoles is { Count: > 0 })
                {
                    var d = drRole.GetString()!;
                    var c = crRole.GetString()!;
                    if (!activeCoaSystemRoles.Contains(d))
                        errors.Add($"PostingRule debitRole '{d}' is not mapped to an active COA account.");
                    if (!activeCoaSystemRoles.Contains(c))
                        errors.Add($"PostingRule creditRole '{c}' is not mapped to an active COA account.");
                }

                if (errors.Count > 0) return Invalid(errors);
            }
            catch (JsonException ex)
            {
                return Invalid([$"Malformed PostingRule JSON: {ex.Message}"]);
            }
        }

        if (policyDomain == PolicyDomains.ApprovalMatrix)
        {
            ApprovalMatrixPayload? matrix;
            try
            {
                matrix = JsonSerializer.Deserialize<ApprovalMatrixPayload>(payloadJson, JsonOptions);
            }
            catch (JsonException ex)
            {
                return Invalid([$"Invalid ApprovalMatrix JSON: {ex.Message}"]);
            }

            if (matrix is null) return Invalid(["ApprovalMatrix payload could not be parsed."]);
            if (matrix.HighValueDisbursementThreshold < 0m)
                errors.Add("HighValueDisbursementThreshold cannot be negative.");
            if (matrix.HighValueLoanThreshold < 0m)
                errors.Add("HighValueLoanThreshold cannot be negative.");
            if (errors.Count > 0) return Invalid(errors);
        }

        if (policyDomain == PolicyDomains.MigsRule)
        {
            MigsPolicyPayload? migs;
            try
            {
                migs = JsonSerializer.Deserialize<MigsPolicyPayload>(payloadJson, JsonOptions);
            }
            catch (JsonException ex)
            {
                return Invalid([$"Invalid MigsRule JSON: {ex.Message}"]);
            }

            if (migs is null) return Invalid(["MigsRule payload could not be parsed."]);
            if (migs.MinimumPaidUpCbu < 0m)
                errors.Add("MinimumPaidUpCbu cannot be negative.");
            if (migs.MaxAllowedPastDueDays < 0 || migs.MaxAllowedPastDueDays > 3650)
                errors.Add("MaxAllowedPastDueDays must be between 0 and 3650.");
            if (migs.MinimumSeminarsPerYear < 0 || migs.MinimumSeminarsPerYear > 50)
                errors.Add("MinimumSeminarsPerYear must be between 0 and 50.");
            if (errors.Count > 0) return Invalid(errors);
        }

        if (policyDomain == PolicyDomains.OperatingToggles)
        {
            OperatingTogglesPayload? toggles;
            try
            {
                toggles = JsonSerializer.Deserialize<OperatingTogglesPayload>(payloadJson, JsonOptions);
            }
            catch (JsonException ex)
            {
                return Invalid([$"Invalid OperatingToggles JSON: {ex.Message}"]);
            }

            if (toggles is null) return Invalid(["OperatingToggles payload could not be parsed."]);
            if (toggles.MaxMemberTradeArLimit < 0m)
                errors.Add("MaxMemberTradeArLimit cannot be negative.");
            if (errors.Count > 0) return Invalid(errors);
        }

        if (policyDomain == PolicyDomains.ControlledList)
        {
            try
            {
                using var doc = JsonDocument.Parse(payloadJson);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return Invalid(["ControlledList payload must be a JSON object mapping list keys to string arrays."]);
                }

                var hasKey = false;
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    hasKey = true;
                    if (prop.Value.ValueKind != JsonValueKind.Array || prop.Value.GetArrayLength() == 0)
                    {
                        errors.Add($"ControlledList '{prop.Name}' must be a non-empty array of strings.");
                        continue;
                    }

                    foreach (var elem in prop.Value.EnumerateArray())
                    {
                        if (elem.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(elem.GetString()))
                        {
                            errors.Add($"ControlledList '{prop.Name}' contains an empty or non-string entry.");
                            break;
                        }
                    }
                }

                if (!hasKey) errors.Add("ControlledList payload must contain at least one taxonomy list.");
                if (errors.Count > 0) return Invalid(errors);
            }
            catch (JsonException ex)
            {
                return Invalid([$"Malformed ControlledList JSON: {ex.Message}"]);
            }
        }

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

        return new PolicyDryRunPreviewDto(true, [], 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, []);
    }

    private static decimal ComputeDiminishingLevelPayment(decimal principal, decimal monthlyRate, int termMonths)
    {
        if (monthlyRate == 0m)
        {
            return decimal.Round(principal / termMonths, 2, MidpointRounding.AwayFromZero);
        }

        var factor = 1m;
        for (var i = 0; i < termMonths; i++)
        {
            factor *= 1m + monthlyRate;
        }

        return decimal.Round(principal * (monthlyRate * factor) / (factor - 1m), 2, MidpointRounding.AwayFromZero);
    }

    private static PolicyDryRunPreviewDto Invalid(IReadOnlyList<string> errors) =>
        new(false, errors, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, []);
}
