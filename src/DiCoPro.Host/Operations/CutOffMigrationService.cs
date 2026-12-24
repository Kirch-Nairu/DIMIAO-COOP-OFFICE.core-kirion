using System.Globalization;
using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.AuditPrivacy.Contracts;
using DiCoPro.Modules.CapitalDeposits.Contracts;
using DiCoPro.Modules.Lending.Contracts;
using DiCoPro.Modules.Membership.Contracts;
using DiCoPro.Modules.PlatformTenancy.Contracts;
using DiCoPro.Modules.Treasury.Contracts;

namespace DiCoPro.Host.Operations;

public sealed record MigrationValidationError(string FileKind, int RowNumber, string Field, string Message);

public sealed record MigrationDryRunPreviewDto(
    bool IsValid,
    int MemberRowCount,
    int OpeningLoanCount,
    decimal TotalOpeningCbu,
    decimal TotalOpeningSavings,
    decimal TotalOpeningLoansReceivable,
    decimal TotalOpeningCashBank,
    IReadOnlyList<MigrationValidationError> Errors);

public sealed record MigrationImportResultDto(
    string Stage,
    DateOnly CutOffDate,
    int MembersImported,
    int OpeningLoansImported,
    decimal TotalOpeningCbu,
    decimal TotalOpeningSavings,
    decimal TotalOpeningLoansReceivable,
    decimal TotalOpeningCashBank,
    string OnboardingState,
    FullParityReportDto ParityReport);

public sealed record CutOffImportPayload(
    DateOnly CutOffDate,
    string MembersCsv,
    string OpeningBalancesCsv,
    string CashBankCsv);

public sealed class CutOffMigrationService(
    IUnitOfWork unitOfWork,
    IBusinessClock clock,
    IActorContext actorContext,
    IPlatformTenancyService tenancyService,
    IMembershipService membershipService,
    ICapitalDepositsService capitalService,
    ILendingService lendingService,
    ITreasuryService treasuryService,
    IAccountingGlService accountingGl,
    ISubledgerParityReportService parityReportService,
    IAuditPrivacyService auditService)
{
    public static (string FileName, string CsvContent) GetTemplateCsv(string kind) =>
        (kind ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "members" => (
                "dicopro-template-members.csv",
                "member_code,first_name,middle_name,last_name,membership_type,membership_status,date_joined,municipality,province,contact_number,ncfrs_registered,ncfrs_number,is_coconut_farmer,is_rice_farmer,farm_area_hectares\n" +
                "DCP-0001,Juan,Santos,Dela Cruz,REGULAR,ACTIVE,2024-01-15,Dimiao,Bohol,09171234567,true,RSBSA-07-0001,true,false,2.50\n"),
            "opening-balances" => (
                "dicopro-template-opening-balances.csv",
                "member_code,cbu_balance,savings_balance,active_loan_no,loan_product_code,loan_remaining_principal,loan_remaining_term_months\n" +
                "DCP-0001,1500.00,450.00,LN-CUT-0001,REGULAR_LOAN,5000.00,4\n"),
            "cash-bank" => (
                "dicopro-template-cash-bank.csv",
                "account_code,opening_balance\n" +
                "CASH_ON_HAND,25000.00\n" +
                "BANK_GENERAL,120000.00\n"),
            _ => throw new NotFoundDomainException($"Unknown migration template '{kind}'. Use members, opening-balances, or cash-bank.")
        };

    public async Task<MigrationDryRunPreviewDto> ValidateAsync(CutOffImportPayload payload, CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        var parsed = await ParseAndValidateInternalAsync(payload, cancellationToken);
        return new MigrationDryRunPreviewDto(
            parsed.Errors.Count == 0,
            parsed.Members.Count,
            parsed.Balances.Count(b => b.LoanRemainingPrincipal > 0m),
            parsed.Balances.Sum(b => b.CbuBalance),
            parsed.Balances.Sum(b => b.SavingsBalance),
            parsed.Balances.Sum(b => b.LoanRemainingPrincipal),
            parsed.CashBanks.Sum(c => c.OpeningBalance),
            parsed.Errors);
    }

    public async Task<MigrationImportResultDto> ExecutePilotImportAsync(CutOffImportPayload payload, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        var office = await tenancyService.GetOfficeProfileAsync(cancellationToken);
        if (office.OnboardingState is OnboardingStates.Step6aPilotImport or OnboardingStates.Step6bCutoffImport or OnboardingStates.Step6cParityLock or OnboardingStates.LiveOperations)
        {
            throw new DomainRuleException(
                "PILOT_IMPORT_NOT_ALLOWED",
                $"Pilot import is only permitted prior to pilot completion (current onboarding state: '{office.OnboardingState}').");
        }

        var parsed = await ParseAndValidateInternalAsync(payload, cancellationToken);
        if (parsed.Errors.Count > 0)
        {
            throw new DomainRuleException("MIGRATION_VALIDATION_FAILED", $"CSV validation failed with {parsed.Errors.Count} error(s): {parsed.Errors[0].Message}");
        }

        if (parsed.Members.Count < 10 || parsed.Members.Count > 20)
        {
            throw new DomainRuleException(
                "PILOT_SIZE_OUT_OF_RANGE",
                $"Mandatory pilot import requires between 10 and 20 members (received {parsed.Members.Count}).");
        }

        return await CommitImportBatchAsync("PILOT_IMPORT", OnboardingStates.Step6aPilotImport, payload.CutOffDate, parsed, actor.UserId, cancellationToken);
    }

    public async Task<OfficeProfileDto> SignOffPilotAsync(string signOffNotes, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        if (string.IsNullOrWhiteSpace(signOffNotes))
        {
            throw new DomainRuleException("SIGNOFF_NOTES_REQUIRED", "Pilot sign-off notes are required.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var office = await tenancyService.GetOfficeProfileAsync(cancellationToken);
            if (office.OnboardingState != OnboardingStates.Step6aPilotImport)
            {
                throw new DomainRuleException("PILOT_NOT_READY", $"Pilot sign-off requires state '{OnboardingStates.Step6aPilotImport}' (current: '{office.OnboardingState}').");
            }

            var parity = await parityReportService.GetFullParityReportAsync(cancellationToken);
            if (!parity.TrialBalanceBalanced || !parity.AllSubledgersReconciled)
            {
                throw new DomainRuleException("PILOT_PARITY_FAILED", "Pilot import failed Trial Balance or Subledger Parity check.");
            }

            await tenancyService.AdvanceOnboardingStateAsync(OnboardingStates.Step6bCutoffImport, office.CutOffDate, cancellationToken);
            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Migration",
                "PilotSignOff",
                "OfficeProfile",
                office.Id.ToString(),
                $"Pilot migration signed off by {actor.Username}: {signOffNotes.Trim()}"), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return await tenancyService.GetOfficeProfileAsync(cancellationToken);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<MigrationImportResultDto> ExecuteFullCutOffImportAsync(CutOffImportPayload payload, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        var office = await tenancyService.GetOfficeProfileAsync(cancellationToken);
        if (office.OnboardingState != OnboardingStates.Step6bCutoffImport)
        {
            throw new DomainRuleException(
                "PILOT_SIGNOFF_REQUIRED",
                $"Full cut-off import requires completed Pilot Sign-Off (state '{OnboardingStates.Step6bCutoffImport}', current: '{office.OnboardingState}').");
        }

        var parsed = await ParseAndValidateInternalAsync(payload, cancellationToken);
        if (parsed.Errors.Count > 0)
        {
            throw new DomainRuleException("MIGRATION_VALIDATION_FAILED", $"CSV validation failed with {parsed.Errors.Count} error(s): {parsed.Errors[0].Message}");
        }

        return await CommitImportBatchAsync("FULL_CUTOFF_IMPORT", OnboardingStates.Step6cParityLock, payload.CutOffDate, parsed, actor.UserId, cancellationToken);
    }

    public async Task<(OfficeProfileDto Office, FullParityReportDto Parity)> LockOpeningBalancesAsync(
        string boardResolutionRef,
        string remarks,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        if (string.IsNullOrWhiteSpace(boardResolutionRef))
        {
            throw new DomainRuleException("BOARD_RESOLUTION_REQUIRED", "Opening Balance Lock requires a Board Resolution Reference.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var office = await tenancyService.GetOfficeProfileAsync(cancellationToken);
            if (office.OnboardingState == OnboardingStates.LiveOperations)
            {
                throw new DomainRuleException("ALREADY_LOCKED", "Opening balances are already locked and system is in LIVE_OPERATIONS.");
            }

            if (office.OnboardingState != OnboardingStates.Step6cParityLock)
            {
                throw new DomainRuleException(
                    "CUTOFF_IMPORT_REQUIRED",
                    $"Opening Balance Lock requires completed Pilot Sign-Off and Full Cut-Off Import (state '{OnboardingStates.Step6cParityLock}', current: '{office.OnboardingState}').");
            }

            if (office.CutoffPreparedByUserId.HasValue &&
                office.CutoffPreparedByUserId.Value == actor.UserId &&
                !office.SmallBranchOverrideEnabled)
            {
                throw new ForbiddenOperationException(
                    "Maker-checker violation: Opening Balance Lock requires dual sign-off by a second distinct user (unless onboarding-locked small-branch override is enabled).");
            }

            var tb = await accountingGl.GetTrialBalanceAsync(cancellationToken);
            if (tb.DraftJournalCount > 0)
            {
                throw new DomainRuleException(
                    "UNPOSTED_DRAFTS_EXIST",
                    $"Opening Balance Lock blocked: {tb.DraftJournalCount} unposted DRAFT journal(s) exist.");
            }

            var parity = await parityReportService.GetFullParityReportAsync(cancellationToken);
            if (!parity.TrialBalanceBalanced || !parity.AllSubledgersReconciled)
            {
                throw new DomainRuleException(
                    "PARITY_GATE_FAILED",
                    $"Opening Balance Lock blocked: TB Diff={parity.TrialBalanceDifference:N2}, AllSubledgersReconciled={parity.AllSubledgersReconciled}.");
            }

            await tenancyService.AdvanceOnboardingStateAsync(OnboardingStates.LiveOperations, office.CutOffDate ?? clock.BusinessDate, cancellationToken);
            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Migration",
                "OpeningBalanceLock",
                "OfficeProfile",
                office.Id.ToString(),
                $"Opening Balance Lock approved by {actor.Username} under {boardResolutionRef.Trim()} (TB Diff = 0.00, 5/5 Subledgers Reconciled). System is now LIVE_OPERATIONS. {remarks}",
                BoardResolutionRef: boardResolutionRef.Trim(),
                OverrideUsed: office.CutoffPreparedByUserId == actor.UserId && office.SmallBranchOverrideEnabled), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return (await tenancyService.GetOfficeProfileAsync(cancellationToken), parity);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    private async Task<MigrationImportResultDto> CommitImportBatchAsync(
        string stage,
        string nextOnboardingState,
        DateOnly cutOffDate,
        ParsedMigrationBatch parsed,
        Guid preparedByUserId,
        CancellationToken cancellationToken)
    {
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var memberIdByCode = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);

            foreach (var m in parsed.Members)
            {
                var created = await membershipService.RegisterMemberInActiveTxAsync(m, cancellationToken);
                memberIdByCode[created.MemberCode] = created.Id;
            }

            // Build one balanced compound Opening Balance Journal Entry for the entire batch
            var totalCbu = parsed.Balances.Sum(b => b.CbuBalance);
            var totalSavings = parsed.Balances.Sum(b => b.SavingsBalance);
            var totalLoans = parsed.Balances.Sum(b => b.LoanRemainingPrincipal);

            var jvLines = new List<JournalLineInput>();
            var resolvedCashAccounts = new List<(CashBankAccountDto Account, decimal Amount)>();
            foreach (var cb in parsed.CashBanks)
            {
                if (cb.OpeningBalance <= 0m) continue;
                var acct = await treasuryService.GetAccountByCodeAsync(cb.AccountCode, cancellationToken);
                resolvedCashAccounts.Add((acct, cb.OpeningBalance));
                jvLines.Add(new JournalLineInput(acct.GlAccountId, null, cb.OpeningBalance, 0m, Memo: $"Opening {acct.AccountName}"));
            }

            if (totalLoans > 0m)
            {
                jvLines.Add(new JournalLineInput(null, SystemAccountRoles.LoansReceivable, totalLoans, 0m, Memo: $"Opening Loans Receivable ({stage})"));
            }

            if (totalCbu > 0m)
            {
                jvLines.Add(new JournalLineInput(null, SystemAccountRoles.MembersShareCapital, 0m, totalCbu, Memo: $"Opening Members' Share Capital ({stage})"));
            }

            if (totalSavings > 0m)
            {
                jvLines.Add(new JournalLineInput(null, SystemAccountRoles.MembersSavingsDeposits, 0m, totalSavings, Memo: $"Opening Members' Savings ({stage})"));
            }

            var totalDr = jvLines.Sum(l => l.Debit);
            var totalCr = jvLines.Sum(l => l.Credit);
            if (totalDr > totalCr)
            {
                jvLines.Add(new JournalLineInput(null, SystemAccountRoles.OpeningBalanceEquity, 0m, totalDr - totalCr, Memo: $"Opening Balance Equity offset ({stage})"));
            }
            else if (totalCr > totalDr)
            {
                jvLines.Add(new JournalLineInput(null, SystemAccountRoles.OpeningBalanceEquity, totalCr - totalDr, 0m, Memo: $"Opening Balance Equity offset ({stage})"));
            }

            Guid? batchJvId = null;
            if (jvLines.Count >= 2)
            {
                var jv = await accountingGl.PostOperationalEntryInActiveTxAsync(new PostJournalCommand(
                    cutOffDate,
                    $"Cut-off opening balance batch ({stage}, {parsed.Members.Count} members)",
                    "Migration",
                    stage,
                    $"{stage}-{Guid.NewGuid()}",
                    jvLines,
                    ForcePosted: true,
                    AllowDraftStagingByPolicy: false), cancellationToken);
                batchJvId = jv.Id;
            }

            foreach (var (acct, amt) in resolvedCashAccounts)
            {
                await treasuryService.RecordMovementInActiveTxAsync(new RecordTreasuryMovementCommand(
                    acct.Id, cutOffDate, "OPENING", amt, "Opening Cut-Off Balance", "Migration", $"{stage}-{acct.AccountCode}",
                    OrCvRef: "OPENING", JournalEntryId: batchJvId), cancellationToken);
            }

            var loansImported = 0;
            foreach (var b in parsed.Balances)
            {
                if (!memberIdByCode.TryGetValue(b.MemberCode, out var memberId))
                {
                    var existing = await membershipService.FindMemberSummaryByCodeAsync(b.MemberCode, cancellationToken)
                        ?? throw new DomainRuleException("UNKNOWN_MIGRATION_MEMBER", $"Member code '{b.MemberCode}' in opening balances was not found.");
                    memberId = existing.Id;
                }

                if (b.CbuBalance > 0m)
                {
                    await capitalService.PostOpeningBalanceInActiveTxAsync(
                        memberId, CapitalAccountTypes.Cbu, cutOffDate, b.CbuBalance, $"{stage}-CBU-{b.MemberCode}", batchJvId!.Value, cancellationToken);
                }

                if (b.SavingsBalance > 0m)
                {
                    await capitalService.PostOpeningBalanceInActiveTxAsync(
                        memberId, CapitalAccountTypes.Savings, cutOffDate, b.SavingsBalance, $"{stage}-SAV-{b.MemberCode}", batchJvId!.Value, cancellationToken);
                }

                if (b.LoanRemainingPrincipal > 0m)
                {
                    await lendingService.PostOpeningLoanInActiveTxAsync(
                        memberId, b.ActiveLoanNo!, b.LoanProductCode!, b.LoanRemainingPrincipal,
                        b.LoanRemainingTermMonths, cutOffDate, batchJvId!.Value, cancellationToken);
                    loansImported++;
                }
            }

            await tenancyService.AdvanceOnboardingStateAsync(
                nextOnboardingState,
                cutOffDate,
                cancellationToken,
                stage == "FULL_CUTOFF_IMPORT" ? preparedByUserId : null);
            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Migration",
                stage,
                "MigrationBatch",
                cutOffDate.ToString("yyyy-MM-dd"),
                $"Completed {stage}: {parsed.Members.Count} members, {loansImported} opening loans, CBU {totalCbu:N2}, Savings {totalSavings:N2}, Loans {totalLoans:N2}, Cash/Bank {resolvedCashAccounts.Sum(x => x.Amount):N2}."), cancellationToken);

            var parity = await parityReportService.GetFullParityReportAsync(cancellationToken);
            await unitOfWork.CommitAsync(cancellationToken);

            return new MigrationImportResultDto(
                stage, cutOffDate, parsed.Members.Count, loansImported,
                totalCbu, totalSavings, totalLoans, resolvedCashAccounts.Sum(x => x.Amount),
                nextOnboardingState, parity);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    private async Task<ParsedMigrationBatch> ParseAndValidateInternalAsync(CutOffImportPayload payload, CancellationToken cancellationToken)
    {
        var errors = new List<MigrationValidationError>();
        var members = new List<RegisterMemberCommand>();
        var balances = new List<ParsedOpeningBalanceRow>();
        var cashBanks = new List<ParsedCashBankRow>();

        var seenMemberCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenBalanceMemberCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenLoanNos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenCashAccountCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var existingTreasuryCodes = (await treasuryService.ListCashBankAccountsAsync(cancellationToken))
            .Select(a => a.AccountCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // 1. Members CSV (15 exact columns; RFC-4180 quoted-comma aware; catches column shifts!)
        var memberLines = SplitCsvLines(payload.MembersCsv);
        for (var i = 1; i < memberLines.Count; i++)
        {
            var cols = ParseRfc4180CsvRow(memberLines[i]);
            if (cols.Count != 15)
            {
                errors.Add(new MigrationValidationError("members", i + 1, "columns", $"Column shift detected: expected 15 columns, got {cols.Count}."));
                continue;
            }

            var code = cols[0].Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code))
            {
                errors.Add(new MigrationValidationError("members", i + 1, "member_code", "Member code is required."));
                continue;
            }

            if (!seenMemberCodes.Add(code))
            {
                errors.Add(new MigrationValidationError("members", i + 1, "member_code", $"Duplicate member_code '{code}' in CSV."));
                continue;
            }

            if (await membershipService.FindMemberSummaryByCodeAsync(code, cancellationToken) is not null)
            {
                errors.Add(new MigrationValidationError("members", i + 1, "member_code", $"Member code '{code}' already exists in database."));
                continue;
            }

            if (!DateOnly.TryParse(cols[6].Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateJoined))
            {
                errors.Add(new MigrationValidationError("members", i + 1, "date_joined", $"Invalid date_joined '{cols[6]}'."));
                continue;
            }

            decimal? farmArea = null;
            if (!string.IsNullOrWhiteSpace(cols[14]))
            {
                if (!decimal.TryParse(cols[14].Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedArea) || parsedArea < 0m)
                {
                    errors.Add(new MigrationValidationError("members", i + 1, "farm_area_hectares", $"Invalid farm_area_hectares '{cols[14]}'."));
                    continue;
                }

                farmArea = parsedArea;
            }

            members.Add(new RegisterMemberCommand(
                code,
                cols[1].Trim(),
                string.IsNullOrWhiteSpace(cols[2]) ? null : cols[2].Trim(),
                cols[3].Trim(),
                null,
                cols[4].Trim().ToUpperInvariant(),
                cols[5].Trim().ToUpperInvariant(),
                dateJoined,
                Municipality: cols[7].Trim(),
                Province: cols[8].Trim(),
                ContactNumber: cols[9].Trim(),
                NcfrsRegistered: ParseBool(cols[10]),
                NcfrsNumber: string.IsNullOrWhiteSpace(cols[11]) ? null : cols[11].Trim(),
                IsCoconutFarmer: ParseBool(cols[12]),
                IsRiceFarmer: ParseBool(cols[13]),
                FarmAreaHectares: farmArea));
        }

        // 2. Opening Balances CSV (7 exact columns; validates cross-file member existence, duplicate balances, and DB loan_no!)
        var balLines = SplitCsvLines(payload.OpeningBalancesCsv);
        for (var i = 1; i < balLines.Count; i++)
        {
            var cols = ParseRfc4180CsvRow(balLines[i]);
            if (cols.Count != 7)
            {
                errors.Add(new MigrationValidationError("opening-balances", i + 1, "columns", $"Column shift detected: expected 7 columns, got {cols.Count}."));
                continue;
            }

            var code = cols[0].Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code))
            {
                errors.Add(new MigrationValidationError("opening-balances", i + 1, "member_code", "Member code is required."));
                continue;
            }

            if (!seenBalanceMemberCodes.Add(code))
            {
                errors.Add(new MigrationValidationError("opening-balances", i + 1, "member_code", $"Duplicate opening balance row for member '{code}'."));
                continue;
            }

            if (!seenMemberCodes.Contains(code) && await membershipService.FindMemberSummaryByCodeAsync(code, cancellationToken) is null)
            {
                errors.Add(new MigrationValidationError("opening-balances", i + 1, "member_code", $"Member code '{code}' was not found in members CSV or existing registry."));
                continue;
            }

            if (!decimal.TryParse(cols[1].Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var cbu) || cbu < 0m)
            {
                errors.Add(new MigrationValidationError("opening-balances", i + 1, "cbu_balance", $"Invalid numeric cbu_balance '{cols[1]}'."));
                continue;
            }

            if (!decimal.TryParse(cols[2].Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var sav) || sav < 0m)
            {
                errors.Add(new MigrationValidationError("opening-balances", i + 1, "savings_balance", $"Invalid numeric savings_balance '{cols[2]}'."));
                continue;
            }

            var loanNo = cols[3].Trim().ToUpperInvariant();
            var prodCode = string.IsNullOrWhiteSpace(cols[4]) ? "REGULAR_LOAN" : cols[4].Trim().ToUpperInvariant();
            if (!decimal.TryParse(string.IsNullOrWhiteSpace(cols[5]) ? "0" : cols[5].Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var loanPrin) || loanPrin < 0m)
            {
                errors.Add(new MigrationValidationError("opening-balances", i + 1, "loan_remaining_principal", $"Invalid numeric loan_remaining_principal '{cols[5]}'."));
                continue;
            }

            if (!int.TryParse(string.IsNullOrWhiteSpace(cols[6]) ? "0" : cols[6].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var loanTerm) || loanTerm < 0)
            {
                errors.Add(new MigrationValidationError("opening-balances", i + 1, "loan_remaining_term_months", $"Invalid integer loan_remaining_term_months '{cols[6]}'."));
                continue;
            }

            if (loanPrin > 0m)
            {
                if (string.IsNullOrWhiteSpace(loanNo) || !seenLoanNos.Add(loanNo))
                {
                    errors.Add(new MigrationValidationError("opening-balances", i + 1, "active_loan_no", $"Unique active_loan_no required when loan_remaining_principal > 0 ('{loanNo}')."));
                    continue;
                }

                if (await lendingService.LoanNumberExistsAsync(loanNo, cancellationToken))
                {
                    errors.Add(new MigrationValidationError("opening-balances", i + 1, "active_loan_no", $"Loan number '{loanNo}' already exists in database."));
                    continue;
                }

                if (loanTerm < 1) loanTerm = 1;
            }

            balances.Add(new ParsedOpeningBalanceRow(code, Money.Php(cbu).Amount, Money.Php(sav).Amount, loanNo, prodCode, Money.Php(loanPrin).Amount, loanTerm));
        }

        // 3. Cash/Bank Opening CSV (2 exact columns; validates unique & existing treasury account codes)
        var cbLines = SplitCsvLines(payload.CashBankCsv);
        for (var i = 1; i < cbLines.Count; i++)
        {
            var cols = ParseRfc4180CsvRow(cbLines[i]);
            if (cols.Count != 2)
            {
                errors.Add(new MigrationValidationError("cash-bank", i + 1, "columns", $"Column shift detected: expected 2 columns, got {cols.Count}."));
                continue;
            }

            var acctCode = cols[0].Trim().ToUpperInvariant();
            if (!seenCashAccountCodes.Add(acctCode))
            {
                errors.Add(new MigrationValidationError("cash-bank", i + 1, "account_code", $"Duplicate cash/bank account_code '{acctCode}' in CSV."));
                continue;
            }

            if (!existingTreasuryCodes.Contains(acctCode))
            {
                errors.Add(new MigrationValidationError("cash-bank", i + 1, "account_code", $"Cash/bank account_code '{acctCode}' does not exist in configured Treasury accounts."));
                continue;
            }

            if (!decimal.TryParse(cols[1].Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var amt) || amt < 0m)
            {
                errors.Add(new MigrationValidationError("cash-bank", i + 1, "opening_balance", $"Invalid opening_balance '{cols[1]}'."));
                continue;
            }

            cashBanks.Add(new ParsedCashBankRow(acctCode, Money.Php(amt).Amount));
        }

        return new ParsedMigrationBatch(members, balances, cashBanks, errors);
    }

    /// <summary>
    /// Minimal RFC-4180 CSV row parser supporting quoted fields with embedded commas and escaped double quotes ("").
    /// </summary>
    public static List<string> ParseRfc4180CsvRow(string line)
    {
        var fields = new List<string>();
        var current = new System.Text.StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    current.Append(ch);
                }
            }
            else
            {
                if (ch == ',')
                {
                    fields.Add(current.ToString());
                    current.Clear();
                }
                else if (ch == '"' && current.Length == 0)
                {
                    inQuotes = true;
                }
                else
                {
                    current.Append(ch);
                }
            }
        }

        fields.Add(current.ToString());
        return fields;
    }

    private static List<string> SplitCsvLines(string? csv) =>
        string.IsNullOrWhiteSpace(csv)
            ? []
            : csv.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static bool ParseBool(string raw) =>
        raw.Trim().Equals("true", StringComparison.OrdinalIgnoreCase) || raw.Trim() == "1" || raw.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase);

    private sealed record ParsedOpeningBalanceRow(string MemberCode, decimal CbuBalance, decimal SavingsBalance, string? ActiveLoanNo, string? LoanProductCode, decimal LoanRemainingPrincipal, int LoanRemainingTermMonths);
    private sealed record ParsedCashBankRow(string AccountCode, decimal OpeningBalance);
    private sealed record ParsedMigrationBatch(List<RegisterMemberCommand> Members, List<ParsedOpeningBalanceRow> Balances, List<ParsedCashBankRow> CashBanks, List<MigrationValidationError> Errors);
}
