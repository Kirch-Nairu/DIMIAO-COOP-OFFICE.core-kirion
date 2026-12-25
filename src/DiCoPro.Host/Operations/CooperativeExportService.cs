using System.Globalization;
using System.Text;
using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.AuditPrivacy.Contracts;
using DiCoPro.Modules.CapitalDeposits.Contracts;
using DiCoPro.Modules.CommercialPatronage.Contracts;
using DiCoPro.Modules.Lending.Contracts;
using DiCoPro.Modules.Membership.Contracts;

namespace DiCoPro.Host.Operations;

/// <summary>
/// Role-gated, RA 10173-audited CAPR and external auditor CSV exports.
/// Neutralizes spreadsheet formula injection (=, +, -, @) and uses RFC-4180 escaping.
/// </summary>
public sealed class CooperativeExportService(
    IActorContext actorContext,
    IBusinessClock clock,
    IMembershipService membershipService,
    ICapitalDepositsService capitalService,
    ILendingService lendingService,
    IAccountingGlService accountingGl,
    ICommercialPatronageService commercialService,
    IAuditPrivacyService auditService)
{
    public async Task<(string FileName, byte[] Bytes)> ExportMembersCsvAsync(CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(
            CooperativeRoles.BranchHead,
            CooperativeRoles.Bookkeeper,
            CooperativeRoles.AuditOversight,
            CooperativeRoles.SystemAdmin);

        var allMembers = new List<MemberSummaryDto>();
        const int pageSize = 500;
        var page = 1;
        while (true)
        {
            var (items, total) = await membershipService.ListMembersPagedAsync(null, null, page, pageSize, cancellationToken);
            allMembers.AddRange(items);
            if (allMembers.Count >= total || items.Count == 0) break;
            page++;
        }

        var sb = new StringBuilder();
        sb.AppendLine("member_code,full_name,membership_type,membership_status,date_joined,municipality,province,masked_contact_number,ncfrs_registered,masked_ncfrs_number,is_coconut_farmer,is_rice_farmer,farm_area_hectares");
        foreach (var m in allMembers)
        {
            sb.AppendLine(string.Join(",",
                Csv(m.MemberCode),
                Csv(m.FullName),
                Csv(m.MembershipType),
                Csv(m.MembershipStatus),
                Csv(m.DateJoined.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                Csv(m.Municipality),
                Csv(m.Province),
                Csv(m.MaskedContactNumber),
                m.NcfrsRegistered ? "true" : "false",
                Csv(m.MaskedNcfrsNumber),
                m.IsCoconutFarmer ? "true" : "false",
                m.IsRiceFarmer ? "true" : "false",
                m.FarmAreaHectares.HasValue ? m.FarmAreaHectares.Value.ToString("0.00", CultureInfo.InvariantCulture) : ""));
        }

        // RA 10173 mandatory PII access & audit trail on member directory export
        await auditService.WritePiiAccessAsync(new WritePiiAccessCommand(
            "MEMBER_DIRECTORY_CSV_EXPORT",
            null,
            $"Exported member directory CSV ({allMembers.Count} member rows) by {actor.Username} ({actor.Role})."), cancellationToken);

        await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
            "Exports",
            "ExportMembersCsv",
            "MemberRegistry",
            clock.BusinessDate.ToString("yyyy-MM-dd"),
            $"CAPR member directory CSV exported ({allMembers.Count} rows)."), cancellationToken);

        return ($"dicopro-members-{clock.BusinessDate:yyyyMMdd}.csv", Encoding.UTF8.GetBytes(sb.ToString()));
    }

    public async Task<(string FileName, byte[] Bytes)> ExportLoansAgingCsvAsync(CancellationToken cancellationToken)
    {
        actorContext.RequireRole(
            CooperativeRoles.LoanOfficer,
            CooperativeRoles.Bookkeeper,
            CooperativeRoles.BranchHead,
            CooperativeRoles.AuditOversight,
            CooperativeRoles.SystemAdmin);

        var asOf = clock.BusinessDate;
        var allLoans = new List<LoanDto>();
        const int pageSize = 500;
        var page = 1;
        while (true)
        {
            var (items, total) = await lendingService.ListLoansPagedAsync(null, null, null, page, pageSize, cancellationToken);
            allLoans.AddRange(items);
            if (allLoans.Count >= total || items.Count == 0) break;
            page++;
        }

        var sb = new StringBuilder();
        sb.AppendLine("loan_no,pn_ref,member_id,product_code,status,principal_amount,remaining_principal,monthly_interest_rate,release_date,maturity_date,days_past_due,aging_bucket");
        foreach (var loan in allLoans)
        {
            var dpd = 0;
            if (loan.Status is LoanStatuses.Active or LoanStatuses.PastDue or LoanStatuses.Restructured or LoanStatuses.UnderCollection)
            {
                var schedule = await lendingService.GetLoanScheduleAsync(loan.Id, includeSuperseded: false, cancellationToken);
                var oldestOverdue = schedule
                    .Where(i => i.DueDate < asOf &&
                                ((i.PrincipalDue - i.PrincipalPaid) + (i.InterestDue - i.InterestPaid) + (i.PenaltyAssessed - i.PenaltyPaid)) > 0m)
                    .OrderBy(i => i.DueDate)
                    .FirstOrDefault();
                if (oldestOverdue is not null)
                {
                    dpd = Math.Max(0, asOf.DayNumber - oldestOverdue.DueDate.DayNumber);
                }
            }

            var bucket = dpd switch
            {
                0 => "CURRENT",
                <= 30 => "1-30_DAYS",
                <= 60 => "31-60_DAYS",
                <= 90 => "61-90_DAYS",
                _ => "91_PLUS_DAYS"
            };

            sb.AppendLine(string.Join(",",
                Csv(loan.LoanNo),
                Csv(loan.PnRef),
                Csv(loan.MemberId.ToString()),
                Csv(loan.ProductCode),
                Csv(loan.Status),
                loan.PrincipalAmount.ToString("0.00", CultureInfo.InvariantCulture),
                loan.RemainingPrincipal.ToString("0.00", CultureInfo.InvariantCulture),
                loan.MonthlyInterestRate.ToString("0.0000", CultureInfo.InvariantCulture),
                Csv(loan.ReleaseDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                Csv(loan.MaturityDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                dpd.ToString(CultureInfo.InvariantCulture),
                Csv(bucket)));
        }

        await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
            "Exports",
            "ExportLoansAgingCsv",
            "LoanPortfolio",
            asOf.ToString("yyyy-MM-dd"),
            $"Exported loan portfolio aging CSV ({allLoans.Count} loans)."), cancellationToken);

        return ($"dicopro-loans-aging-{asOf:yyyyMMdd}.csv", Encoding.UTF8.GetBytes(sb.ToString()));
    }

    public async Task<(string FileName, byte[] Bytes)> ExportCapitalBalancesCsvAsync(CancellationToken cancellationToken)
    {
        actorContext.RequireRole(
            CooperativeRoles.Cashier,
            CooperativeRoles.Bookkeeper,
            CooperativeRoles.BranchHead,
            CooperativeRoles.AuditOversight,
            CooperativeRoles.SystemAdmin);

        var rows = await capitalService.ListAllMemberBalancesAsync(cancellationToken);
        var sb = new StringBuilder();
        sb.AppendLine("member_code,full_name,membership_status,cbu_balance,savings_balance,total_balance");
        foreach (var r in rows)
        {
            sb.AppendLine(string.Join(",",
                Csv(r.MemberCode),
                Csv(r.FullName),
                Csv(r.MembershipStatus),
                r.CbuBalance.ToString("0.00", CultureInfo.InvariantCulture),
                r.SavingsBalance.ToString("0.00", CultureInfo.InvariantCulture),
                r.TotalBalance.ToString("0.00", CultureInfo.InvariantCulture)));
        }

        await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
            "Exports",
            "ExportCapitalBalancesCsv",
            "CapitalDeposits",
            clock.BusinessDate.ToString("yyyy-MM-dd"),
            $"Exported CBU & Savings balances CSV ({rows.Count} members)."), cancellationToken);

        return ($"dicopro-capital-balances-{clock.BusinessDate:yyyyMMdd}.csv", Encoding.UTF8.GetBytes(sb.ToString()));
    }

    public async Task<(string FileName, byte[] Bytes)> ExportTrialBalanceCsvAsync(DateOnly? asOfDate, CancellationToken cancellationToken)
    {
        actorContext.RequireRole(
            CooperativeRoles.Bookkeeper,
            CooperativeRoles.BranchHead,
            CooperativeRoles.AuditOversight,
            CooperativeRoles.SystemAdmin);

        var tb = await accountingGl.GetTrialBalanceAsync(asOfDate, null, null, cancellationToken);
        var sb = new StringBuilder();
        sb.AppendLine("account_code,legacy_account_code,account_title,account_type,total_debits,total_credits,net_debit_less_credit");
        foreach (var r in tb.Rows)
        {
            sb.AppendLine(string.Join(",",
                Csv(r.AccountCode),
                Csv(r.LegacyAccountCode),
                Csv(r.AccountTitle),
                Csv(r.AccountType),
                r.TotalDebits.ToString("0.00", CultureInfo.InvariantCulture),
                r.TotalCredits.ToString("0.00", CultureInfo.InvariantCulture),
                r.NetDebitLessCredit.ToString("0.00", CultureInfo.InvariantCulture)));
        }

        await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
            "Exports",
            "ExportTrialBalanceCsv",
            "TrialBalance",
            tb.AsOfBusinessDate.ToString("yyyy-MM-dd"),
            $"Exported Trial Balance CSV as of {tb.AsOfBusinessDate:yyyy-MM-dd} (Dr {tb.TotalDebits:N2} / Cr {tb.TotalCredits:N2})."), cancellationToken);

        return ($"dicopro-trial-balance-{tb.AsOfBusinessDate:yyyyMMdd}.csv", Encoding.UTF8.GetBytes(sb.ToString()));
    }

    public async Task<(string FileName, byte[] Bytes)> ExportPatronageCsvAsync(int? fiscalYear, CancellationToken cancellationToken)
    {
        actorContext.RequireRole(
            CooperativeRoles.Bookkeeper,
            CooperativeRoles.BranchHead,
            CooperativeRoles.AuditOversight,
            CooperativeRoles.SystemAdmin);

        var year = fiscalYear ?? clock.BusinessDate.Year;
        var rows = await commercialService.ListAllMembersPatronageSummaryAsync(year, cancellationToken);
        var sb = new StringBuilder();
        sb.AppendLine("member_code,full_name,fiscal_year,commercial_purchases_total,open_trade_ar_balance,loan_interest_paid_included,total_patronage_base");
        foreach (var r in rows)
        {
            sb.AppendLine(string.Join(",",
                Csv(r.MemberCode),
                Csv(r.FullName),
                r.FiscalYear.ToString(CultureInfo.InvariantCulture),
                r.CommercialPurchasesTotal.ToString("0.00", CultureInfo.InvariantCulture),
                r.OpenTradeArBalance.ToString("0.00", CultureInfo.InvariantCulture),
                r.LoanInterestPaidIncluded.ToString("0.00", CultureInfo.InvariantCulture),
                r.TotalPatronageBase.ToString("0.00", CultureInfo.InvariantCulture)));
        }

        await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
            "Exports",
            "ExportPatronageCsv",
            "PatronageSummary",
            year.ToString(CultureInfo.InvariantCulture),
            $"Exported annual patronage summary CSV for FY {year} ({rows.Count} members)."), cancellationToken);

        return ($"dicopro-patronage-{year}.csv", Encoding.UTF8.GetBytes(sb.ToString()));
    }

    private static string Csv(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var v = value;
        var trimmed = v.TrimStart();
        if (v[0] is '=' or '+' or '-' or '@' or '\t' or '\r' or '\n' ||
            (trimmed.Length > 0 && trimmed[0] is '=' or '+' or '-' or '@'))
        {
            v = "'" + v;
        }

        if (v.Contains(',') || v.Contains('"') || v.Contains('\n') || v.Contains('\r'))
        {
            return "\"" + v.Replace("\"", "\"\"") + "\"";
        }

        return v;
    }
}
