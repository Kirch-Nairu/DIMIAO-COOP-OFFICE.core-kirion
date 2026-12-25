using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AccountingGl.Contracts;

namespace DiCoPro.Modules.AccountingGl.Domain;

public sealed record CoaSeedAccount(
    string CdaCode,
    string LegacyCode,
    string Title,
    string AccountType,
    string NormalBalance,
    string? SystemRole);

public static class CoaPresetCatalog
{
    public static IReadOnlyList<CoaSeedAccount> AllAccounts { get; } =
    [
        new("11110", "1010", "Cash on Hand", "ASSET", "DEBIT", SystemAccountRoles.CashOnHand),
        new("11120", "1020", "Petty Cash Fund", "ASSET", "DEBIT", SystemAccountRoles.PettyCash),
        new("11130", "1030", "Cash in Bank - General", "ASSET", "DEBIT", SystemAccountRoles.BankGeneral),
        new("11140", "1040", "Cash in Bank - Savings", "ASSET", "DEBIT", SystemAccountRoles.BankSavings),
        new("11410", "1100", "Loans Receivable - Members", "ASSET", "DEBIT", SystemAccountRoles.LoansReceivable),
        new("11419", "1109", "Allowance for Probable Losses on Loans", "ASSET", "CREDIT", SystemAccountRoles.AllowanceForProbableLosses),
        new("11510", "1200", "Accounts Receivable - Trade & Patronage", "ASSET", "DEBIT", SystemAccountRoles.TradeAccountsReceivable),
        new("13110", "1310", "Property, Plant and Equipment (Fixed Assets)", "ASSET", "DEBIT", SystemAccountRoles.FixedAssets),
        new("13190", "1319", "Accumulated Depreciation", "ASSET", "CREDIT", SystemAccountRoles.AccumulatedDepreciation),
        new("21310", "2010", "Accounts Payable", "LIABILITY", "CREDIT", SystemAccountRoles.AccountsPayable),
        new("21110", "2020", "Members' Savings Deposits", "LIABILITY", "CREDIT", SystemAccountRoles.MembersSavingsDeposits),
        new("21410", "2040", "Interest on Share Capital & Patronage Refund Payable", "LIABILITY", "CREDIT", SystemAccountRoles.PatronageRefundIscPayable),
        new("21990", "2030", "Other Liabilities", "LIABILITY", "CREDIT", null),
        new("30110", "3010", "Members' Paid-Up Share Capital (CBU)", "EQUITY", "CREDIT", SystemAccountRoles.MembersShareCapital),
        new("30210", "3020", "Statutory Reserves & Undivided Surplus", "EQUITY", "CREDIT", SystemAccountRoles.ReservesUndividedSurplus),
        new("30220", "3021", "General Reserve Fund", "EQUITY", "CREDIT", SystemAccountRoles.ReserveFund),
        new("30230", "3022", "Cooperative Education & Training Fund (CETF)", "EQUITY", "CREDIT", SystemAccountRoles.CetfFund),
        new("30240", "3023", "Optional Fund", "EQUITY", "CREDIT", SystemAccountRoles.OptionalFund),
        new("30250", "3024", "Community Development Fund (CDF)", "EQUITY", "CREDIT", SystemAccountRoles.CommunityDevelopmentFund),
        new("30990", "3090", "Opening Balance Cut-Off Equity", "EQUITY", "CREDIT", SystemAccountRoles.OpeningBalanceEquity),
        new("40210", "4010", "Product Sales (Rice, Coco Peat, Coco Coir)", "INCOME", "CREDIT", SystemAccountRoles.ProductSales),
        new("40220", "4020", "Service Income (Trucking & Hauling)", "INCOME", "CREDIT", SystemAccountRoles.ServiceIncome),
        new("40110", "4030", "Interest Income - Loans", "INCOME", "CREDIT", SystemAccountRoles.InterestIncomeLoans),
        new("40120", "4035", "Loan Service Charge & Filing Fee Income", "INCOME", "CREDIT", SystemAccountRoles.LoanServiceFeeIncome),
        new("40130", "4036", "Fines, Penalties & Surcharges Income", "INCOME", "CREDIT", SystemAccountRoles.PenaltyIncome),
        new("40410", "4040", "Other Operating Income", "INCOME", "CREDIT", SystemAccountRoles.OtherOperatingIncome),
        new("40420", "4045", "Membership Fees & Application Income", "INCOME", "CREDIT", SystemAccountRoles.MembershipFeesIncome),
        new("50210", "6010", "Salaries and Benefits", "EXPENSE", "DEBIT", null),
        new("50220", "6020", "Transportation and Fuel", "EXPENSE", "DEBIT", null),
        new("50230", "6030", "Utilities Expense", "EXPENSE", "DEBIT", null),
        new("50240", "6040", "Office and Administrative Expenses", "EXPENSE", "DEBIT", SystemAccountRoles.OfficeAdminExpense),
        new("50250", "6050", "Training, Seminars and Meetings", "EXPENSE", "DEBIT", null),
        new("50260", "6060", "Repairs and Maintenance", "EXPENSE", "DEBIT", null),
        new("50270", "6070", "Provision for Probable Losses / Bad Debt Expense", "EXPENSE", "DEBIT", SystemAccountRoles.BadDebtExpense),
        new("50290", "6090", "Other Operating Expenses", "EXPENSE", "DEBIT", null)
    ];

    public static (decimal TotalDebits, decimal TotalCredits) ValidateBalancedLines(IReadOnlyList<JournalLineInput> lines)
    {
        if (lines.Count < 2)
        {
            throw new DomainRuleException("JOURNAL_LINES_REQUIRED", "A double-entry journal requires at least two lines.");
        }

        var totalDr = 0m;
        var totalCr = 0m;
        foreach (var line in lines)
        {
            var dr = Money.Php(line.Debit).Amount;
            var cr = Money.Php(line.Credit).Amount;
            if (dr < 0m || cr < 0m)
            {
                throw new DomainRuleException("NEGATIVE_JOURNAL_AMOUNT", "Journal line amounts cannot be negative.");
            }

            if ((dr > 0m && cr > 0m) || (dr == 0m && cr == 0m))
            {
                throw new DomainRuleException("INVALID_JOURNAL_LINE", "Each journal line must have either a positive debit or a positive credit, never both.");
            }

            totalDr += dr;
            totalCr += cr;
        }

        if (totalDr <= 0m || totalDr != totalCr)
        {
            throw new DomainRuleException(
                "JOURNAL_UNBALANCED",
                $"Journal entry is unbalanced: Total Debits ({totalDr:N2}) != Total Credits ({totalCr:N2}).");
        }

        return (totalDr, totalCr);
    }
}
