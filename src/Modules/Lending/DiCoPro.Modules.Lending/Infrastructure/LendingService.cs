using System.Text.Json;
using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.AuditPrivacy.Contracts;
using DiCoPro.Modules.CapitalDeposits.Contracts;
using DiCoPro.Modules.Documents.Contracts;
using DiCoPro.Modules.Lending.Contracts;
using DiCoPro.Modules.Lending.Domain;
using DiCoPro.Modules.Membership.Contracts;
using DiCoPro.Modules.PlatformTenancy.Contracts;
using DiCoPro.Modules.PolicyRules.Contracts;
using DiCoPro.Modules.Treasury.Contracts;
using Npgsql;
using NpgsqlTypes;

namespace DiCoPro.Modules.Lending.Infrastructure;

public sealed class LendingService(
    IUnitOfWork unitOfWork,
    IBusinessClock clock,
    IActorContext actorContext,
    IPlatformTenancyService tenancyService,
    IPolicyRulesService policyService,
    IMembershipService membershipService,
    ICapitalDepositsService capitalService,
    ITreasuryService treasuryService,
    IAccountingGlService accountingGl,
    IPhysicalSerialRegistryService serialRegistry,
    IAuditPrivacyService auditService) : ILendingService, ISubledgerParityProvider
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<LoanDto> ApplyLoanAsync(ApplyLoanCommand command, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.LoanOfficer, CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        await tenancyService.RequireModuleEnabledAsync("Lending", cancellationToken);
        if (string.IsNullOrWhiteSpace(command.Purpose))
        {
            throw new DomainRuleException("LOAN_PURPOSE_REQUIRED", "Loan purpose is required.");
        }

        var appDate = command.ApplicationDate ?? clock.BusinessDate;

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var member = await membershipService.GetMemberSummaryByIdAsync(command.MemberId, cancellationToken);
            if (!string.Equals(member.MembershipStatus, MembershipStatuses.Active, StringComparison.OrdinalIgnoreCase))
            {
                throw new DomainRuleException("INACTIVE_MEMBER_LOAN_BLOCKED", $"Member '{member.MemberCode}' is '{member.MembershipStatus}' and cannot apply for a loan.");
            }

            var (policyVersion, policyPayload) = await policyService.GetActiveLoanProductPolicyAsync(command.ProductCode, appDate, cancellationToken);
            var termMonths = command.TermMonths ?? policyPayload.StandardTermMonths;
            if (termMonths < 1 || termMonths > 120)
            {
                throw new DomainRuleException("INVALID_LOAN_TERM", "Loan term must be between 1 and 120 months.");
            }

            var breakdown = LoanCalculationEngine.ComputeReleaseBreakdown(command.PrincipalAmount, policyPayload);

            // Configurable loan underwriting guards (concurrent active loans, CBU multiple, past-due / MIGS gate)
            var uwFindings = new List<string>();
            await using (var cntCmd = unitOfWork.Connection.CreateCommand())
            {
                cntCmd.Transaction = unitOfWork.CurrentTransaction;
                cntCmd.CommandText = """
                    SELECT COUNT(*)
                    FROM lending.loans
                    WHERE member_id = @mid
                      AND status IN ('ACTIVE', 'PAST_DUE', 'RESTRUCTURED', 'UNDER_COLLECTION');
                    """;
                cntCmd.Parameters.AddWithValue("mid", member.Id);
                var activeLoanCount = Convert.ToInt32(await cntCmd.ExecuteScalarAsync(cancellationToken));
                if (policyPayload.MaxConcurrentActiveLoans > 0 && activeLoanCount >= policyPayload.MaxConcurrentActiveLoans)
                {
                    uwFindings.Add($"Member already has {activeLoanCount} active loan(s) (limit: {policyPayload.MaxConcurrentActiveLoans}).");
                }
            }

            var cbuBal = await capitalService.GetMemberBalanceAsync(member.Id, CapitalAccountTypes.Cbu, cancellationToken);
            if (policyPayload.MaxLoanToCbuMultiple > 0m)
            {
                var maxByCbu = Money.Php(cbuBal * policyPayload.MaxLoanToCbuMultiple).Amount;
                if (breakdown.PrincipalAmount > maxByCbu)
                {
                    uwFindings.Add($"Requested principal {breakdown.PrincipalAmount:N2} exceeds {policyPayload.MaxLoanToCbuMultiple:G29}x paid-up CBU cap ({maxByCbu:N2}).");
                }
            }

            var maxDpd = await GetMemberMaxPastDueDaysAsync(member.Id, appDate, cancellationToken);
            if (maxDpd > 0)
            {
                uwFindings.Add($"Member currently has overdue installment(s) ({maxDpd} days past due).");
            }

            var isHardBlock = string.Equals(policyPayload.UnderwritingGateMode, UnderwritingGateModes.HardBlock, StringComparison.OrdinalIgnoreCase);
            if (isHardBlock)
            {
                var migs = await membershipService.EvaluateMigsAdvisoryAsync(member.Id, cbuBal, maxDpd, cancellationToken);
                if (!migs.IsGoodStanding)
                {
                    uwFindings.AddRange(migs.Findings);
                }

                if (uwFindings.Count > 0)
                {
                    throw new DomainRuleException(
                        "UNDERWRITING_GATE_BLOCKED",
                        $"Loan application blocked by underwriting policy: {string.Join(" ", uwFindings)}");
                }
            }

            var loanId = Guid.NewGuid();
            var loanNo = await GenerateLoanNoAsync(appDate, cancellationToken);
            var now = clock.UtcNow;
            var snapshotJson = JsonSerializer.Serialize(policyPayload, JsonOptions);
            var coMakersJson = command.CoMakers is { Count: > 0 }
                ? JsonSerializer.Serialize(command.CoMakers.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).ToList(), JsonOptions)
                : null;
            var otherCharges = Money.Php(Math.Max(0m, command.OtherCharges)).Amount;

            await using (var cmd = unitOfWork.Connection.CreateCommand())
            {
                cmd.Transaction = unitOfWork.CurrentTransaction;
                cmd.CommandText = """
                    INSERT INTO lending.loans
                        (id, loan_no, member_id, product_code, policy_version_id, contract_policy_snapshot_jsonb, purpose,
                         principal_amount, service_charge_amount, savings_retention_amount, cbu_retention_amount, net_proceeds_amount,
                         interest_method, monthly_interest_rate, term_months, remaining_principal, restructure_count,
                         status, application_date, release_date, maturity_date, release_cash_bank_account_id, release_journal_entry_id,
                         co_makers_jsonb, collateral_notes, payment_method, other_charges,
                         prepared_by_user_id, approved_by_user_id, created_at_utc, updated_at_utc)
                    VALUES
                        (@id, @lno, @mid, @pcode, @pvid, @snap, @purp,
                         @prin, @sc, @sav, @cbu, @net,
                         @imeth, @mrate, @term, @prin, 0,
                         'APPLIED', @adate, NULL, NULL, NULL, NULL,
                         @comakers, @collat, @pmeth, @ochg,
                         @prep, NULL, @now, @now);
                    """;
                cmd.Parameters.AddWithValue("id", loanId);
                cmd.Parameters.AddWithValue("lno", loanNo);
                cmd.Parameters.AddWithValue("mid", member.Id);
                cmd.Parameters.AddWithValue("pcode", policyPayload.ProductCode);
                cmd.Parameters.AddWithValue("pvid", policyVersion.Id);
                cmd.Parameters.Add(new NpgsqlParameter("snap", NpgsqlDbType.Jsonb) { Value = snapshotJson });
                cmd.Parameters.AddWithValue("purp", command.Purpose.Trim());
                cmd.Parameters.AddWithValue("prin", breakdown.PrincipalAmount);
                cmd.Parameters.AddWithValue("sc", breakdown.ServiceChargeAmount);
                cmd.Parameters.AddWithValue("sav", breakdown.SavingsRetentionAmount);
                cmd.Parameters.AddWithValue("cbu", breakdown.CbuRetentionAmount);
                cmd.Parameters.AddWithValue("net", breakdown.NetProceedsAmount);
                cmd.Parameters.AddWithValue("imeth", policyPayload.InterestMethod);
                cmd.Parameters.AddWithValue("mrate", policyPayload.MonthlyInterestRate);
                cmd.Parameters.AddWithValue("term", termMonths);
                cmd.Parameters.AddWithValue("adate", appDate);
                cmd.Parameters.Add(new NpgsqlParameter("comakers", NpgsqlDbType.Jsonb) { Value = (object?)coMakersJson ?? DBNull.Value });
                cmd.Parameters.AddWithValue("collat", (object?)command.CollateralNotes?.Trim() ?? DBNull.Value);
                cmd.Parameters.AddWithValue("pmeth", (object?)command.PaymentMethod?.Trim() ?? DBNull.Value);
                cmd.Parameters.AddWithValue("ochg", otherCharges);
                cmd.Parameters.AddWithValue("prep", actor.UserId);
                cmd.Parameters.AddWithValue("now", now);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            var uwNote = uwFindings.Count > 0 ? $" [Underwriting Warnings: {string.Join("; ", uwFindings)}]" : string.Empty;
            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Lending",
                "ApplyLoan",
                "Loan",
                loanId.ToString(),
                $"Created loan application {loanNo} for {member.MemberCode}: Principal {breakdown.PrincipalAmount:N2}, Net Proceeds {breakdown.NetProceedsAmount:N2} (Policy v{policyVersion.VersionNo} frozen).{uwNote}",
                ReferenceNo: loanNo), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return await GetLoanByIdAsync(loanId, cancellationToken);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<LoanDto> ApproveLoanAsync(Guid loanId, CancellationToken cancellationToken)
    {
        var approver = actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.LoanOfficer, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var (loan, _, preparedBy) = await LockLoanForUpdateAsync(loanId, cancellationToken);
            if (loan.Status != LoanStatuses.Applied)
            {
                throw new DomainRuleException("LOAN_NOT_APPLIED", $"Loan '{loan.LoanNo}' is '{loan.Status}' and cannot be approved.");
            }

            var matrix = await policyService.GetApprovalMatrixAsync(cancellationToken);
            if (loan.PrincipalAmount >= matrix.HighValueLoanThreshold &&
                approver.Role is not (CooperativeRoles.BranchHead or CooperativeRoles.SystemAdmin))
            {
                throw new ForbiddenOperationException(
                    $"High-value loan ({loan.PrincipalAmount:N2} >= {matrix.HighValueLoanThreshold:N2}) requires Branch Head approval.");
            }

            var smallBranchOverride = await tenancyService.IsSmallBranchOverrideEnabledAsync(cancellationToken);
            if (preparedBy == approver.UserId && !smallBranchOverride)
            {
                throw new ForbiddenOperationException("Maker-checker violation: loan must be approved by a second distinct user.");
            }

            await using (var updCmd = unitOfWork.Connection.CreateCommand())
            {
                updCmd.Transaction = unitOfWork.CurrentTransaction;
                updCmd.CommandText = "UPDATE lending.loans SET status = 'APPROVED', approved_by_user_id = @appr, updated_at_utc = @now WHERE id = @id;";
                updCmd.Parameters.AddWithValue("appr", approver.UserId);
                updCmd.Parameters.AddWithValue("now", clock.UtcNow);
                updCmd.Parameters.AddWithValue("id", loanId);
                await updCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Lending",
                "ApproveLoan",
                "Loan",
                loanId.ToString(),
                $"Approved loan {loan.LoanNo} ({loan.PrincipalAmount:N2}) by {approver.Username}.",
                ReferenceNo: loan.LoanNo,
                OverrideUsed: preparedBy == approver.UserId && smallBranchOverride), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return loan with { Status = LoanStatuses.Approved };
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<LoanDto> RejectLoanAsync(Guid loanId, string reason, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.LoanOfficer, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        await tenancyService.RequireModuleEnabledAsync("Lending", cancellationToken);
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new DomainRuleException("REJECTION_REASON_REQUIRED", "A reason is required to reject or cancel a loan application.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var (loan, _, _) = await LockLoanForUpdateAsync(loanId, cancellationToken);
            if (loan.Status is not (LoanStatuses.Applied or LoanStatuses.Approved))
            {
                throw new DomainRuleException("LOAN_NOT_REJECTABLE", $"Loan '{loan.LoanNo}' is '{loan.Status}' and can only be rejected while APPLIED or APPROVED.");
            }

            await using (var updCmd = unitOfWork.Connection.CreateCommand())
            {
                updCmd.Transaction = unitOfWork.CurrentTransaction;
                updCmd.CommandText = "UPDATE lending.loans SET status = 'REJECTED', remaining_principal = 0, follow_up_notes = @reason, updated_at_utc = @now WHERE id = @id;";
                updCmd.Parameters.AddWithValue("reason", reason.Trim());
                updCmd.Parameters.AddWithValue("now", clock.UtcNow);
                updCmd.Parameters.AddWithValue("id", loanId);
                await updCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Lending",
                "RejectLoan",
                "Loan",
                loanId.ToString(),
                $"Rejected/cancelled loan {loan.LoanNo} ({loan.Status} -> REJECTED) by {actor.Username}. Reason: {reason.Trim()}.",
                ReferenceNo: loan.LoanNo), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return loan with { Status = LoanStatuses.Rejected, RemainingPrincipal = 0m, FollowUpNotes = reason.Trim() };
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<LoanDto> ReleaseLoanAsync(
        Guid loanId,
        Guid cashBankAccountId,
        DateOnly releaseDate,
        string? cvRef,
        CancellationToken cancellationToken,
        string? pnRef = null)
    {
        actorContext.RequireRole(CooperativeRoles.Cashier, CooperativeRoles.LoanOfficer, CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var (loan, snapshotJson, _) = await LockLoanForUpdateAsync(loanId, cancellationToken);
            if (loan.Status != LoanStatuses.Approved)
            {
                throw new DomainRuleException("LOAN_NOT_APPROVED", $"Loan '{loan.LoanNo}' is '{loan.Status}' and must be APPROVED before release.");
            }

            var member = await membershipService.GetMemberSummaryByIdAsync(loan.MemberId, cancellationToken);
            var treasuryAcct = await treasuryService.GetAccountByIdAsync(cashBankAccountId, cancellationToken);
            var frozenPolicy = JsonSerializer.Deserialize<LoanProductPolicyPayload>(snapshotJson, JsonOptions)!;

            // Build compound balanced release journal:
            // Dr Loans Receivable (Principal)
            //   Cr Cash/Bank (Net Proceeds)
            //   Cr Service Charge Income (if > 0)
            //   Cr Members' Savings Deposits (if > 0)
            //   Cr Members' Share Capital / CBU (if > 0)
            var journalLines = new List<JournalLineInput>
            {
                new(null, SystemAccountRoles.LoansReceivable, loan.PrincipalAmount, 0m, MemberId: loan.MemberId, LoanId: loan.Id, Memo: $"Loan release {loan.LoanNo}"),
                new(treasuryAcct.GlAccountId, null, 0m, loan.NetProceedsAmount, MemberId: loan.MemberId, LoanId: loan.Id, Memo: $"Net cash proceeds {loan.LoanNo}")
            };

            if (loan.ServiceChargeAmount > 0m)
            {
                journalLines.Add(new(null, SystemAccountRoles.LoanServiceFeeIncome, 0m, loan.ServiceChargeAmount, MemberId: loan.MemberId, LoanId: loan.Id, Memo: $"Service charge {loan.LoanNo}"));
            }

            if (loan.SavingsRetentionAmount > 0m)
            {
                journalLines.Add(new(null, SystemAccountRoles.MembersSavingsDeposits, 0m, loan.SavingsRetentionAmount, MemberId: loan.MemberId, LoanId: loan.Id, Memo: $"Savings retention {loan.LoanNo}"));
            }

            if (loan.CbuRetentionAmount > 0m)
            {
                journalLines.Add(new(null, SystemAccountRoles.MembersShareCapital, 0m, loan.CbuRetentionAmount, MemberId: loan.MemberId, LoanId: loan.Id, Memo: $"CBU retention {loan.LoanNo}"));
            }

            var eventId = $"REL-{loan.Id}";
            if (!string.IsNullOrWhiteSpace(cvRef))
            {
                await serialRegistry.RegisterPhysicalSerialInActiveTxAsync(
                    PhysicalSerialTypes.CashVoucher, cvRef, "Lending", eventId, cancellationToken);
            }

            var cleanPn = string.IsNullOrWhiteSpace(pnRef) ? null : pnRef.Trim().ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(cleanPn))
            {
                await serialRegistry.RegisterPhysicalSerialInActiveTxAsync(
                    PhysicalSerialTypes.PromissoryNote, cleanPn, "Lending", eventId, cancellationToken);
            }

            // Global canonical lock order (Loan -> Capital[CBU, SAVINGS] -> Treasury -> GL) prevents AB-BA deadlocks with CapitalDeposits!
            var jv = await accountingGl.PostOperationalEntryInActiveTxAsync(new PostJournalCommand(
                releaseDate,
                $"Loan release {loan.LoanNo} for {member.MemberCode} ({member.FullName})",
                "Lending",
                "LoanRelease",
                eventId,
                journalLines), cancellationToken);

            // Credit member CBU & Savings subledgers BEFORE locking Treasury cash/bank account!
            if (loan.CbuRetentionAmount > 0m)
            {
                await capitalService.CreditLoanRetentionInActiveTxAsync(
                    loan.MemberId, CapitalAccountTypes.Cbu, releaseDate, loan.CbuRetentionAmount,
                    eventId, jv.Id, cvRef ?? loan.LoanNo, cancellationToken);
            }

            if (loan.SavingsRetentionAmount > 0m)
            {
                await capitalService.CreditLoanRetentionInActiveTxAsync(
                    loan.MemberId, CapitalAccountTypes.Savings, releaseDate, loan.SavingsRetentionAmount,
                    eventId, jv.Id, cvRef ?? loan.LoanNo, cancellationToken);
            }

            // Record Treasury cash disbursement strictly for Net Proceeds (never gross principal!)
            await treasuryService.RecordMovementInActiveTxAsync(new RecordTreasuryMovementCommand(
                cashBankAccountId, releaseDate, "DISBURSEMENT", loan.NetProceedsAmount, member.FullName,
                "Lending", eventId, MemberId: loan.MemberId, OrCvRef: cvRef ?? loan.LoanNo, JournalEntryId: jv.Id), cancellationToken);

            // Generate exact centavo amortization schedule from frozen contract snapshot
            var schedule = LoanCalculationEngine.GenerateSchedule(
                loan.PrincipalAmount, frozenPolicy.MonthlyInterestRate, loan.TermMonths, frozenPolicy.InterestMethod, releaseDate);
            var maturityDate = schedule[^1].DueDate;

            await InsertScheduleVersionAsync(
                loan.Id, versionNo: 1, "INITIAL_RELEASE", frozenPolicy.InterestMethod,
                frozenPolicy.MonthlyInterestRate, loan.TermMonths, loan.PrincipalAmount, schedule, cancellationToken);

            await using (var updCmd = unitOfWork.Connection.CreateCommand())
            {
                updCmd.Transaction = unitOfWork.CurrentTransaction;
                updCmd.CommandText = """
                    UPDATE lending.loans
                    SET status = 'ACTIVE',
                        release_date = @rdate,
                        maturity_date = @mdate,
                        release_cash_bank_account_id = @cbid,
                        release_journal_entry_id = @jeid,
                        pn_ref = COALESCE(@pn, pn_ref),
                        updated_at_utc = @now
                    WHERE id = @id;
                    """;
                updCmd.Parameters.AddWithValue("rdate", releaseDate);
                updCmd.Parameters.AddWithValue("mdate", maturityDate);
                updCmd.Parameters.AddWithValue("cbid", cashBankAccountId);
                updCmd.Parameters.AddWithValue("jeid", jv.Id);
                updCmd.Parameters.AddWithValue("pn", (object?)cleanPn ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("now", clock.UtcNow);
                updCmd.Parameters.AddWithValue("id", loan.Id);
                await updCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Lending",
                "ReleaseLoan",
                "Loan",
                loan.Id.ToString(),
                $"Released loan {loan.LoanNo}: Principal {loan.PrincipalAmount:N2}, Net Proceeds {loan.NetProceedsAmount:N2}, SC {loan.ServiceChargeAmount:N2}, Sav {loan.SavingsRetentionAmount:N2}, CBU {loan.CbuRetentionAmount:N2} (JV {jv.VoucherNo}).",
                ReferenceNo: cvRef ?? loan.LoanNo), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return loan with
            {
                Status = LoanStatuses.Active,
                ReleaseDate = releaseDate,
                MaturityDate = maturityDate,
                ReleaseJournalEntryId = jv.Id,
                PnRef = cleanPn ?? loan.PnRef
            };
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<LoanPaymentDto> RecordLoanPaymentAsync(
        Guid loanId,
        Guid cashBankAccountId,
        DateOnly businessDate,
        decimal amount,
        string? orRef,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.Cashier, CooperativeRoles.LoanOfficer, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        var amt = Money.Php(amount).Amount;
        if (amt <= 0m)
        {
            throw new DomainRuleException("INVALID_PAYMENT_AMOUNT", "Loan payment amount must be positive.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var (loan, snapshotJson, _) = await LockLoanForUpdateAsync(loanId, cancellationToken);
            if (loan.Status is not (LoanStatuses.Active or LoanStatuses.PastDue or LoanStatuses.Restructured or LoanStatuses.UnderCollection))
            {
                throw new DomainRuleException("LOAN_NOT_PAYABLE", $"Loan '{loan.LoanNo}' is in status '{loan.Status}' and cannot accept payments.");
            }

            var frozenPolicy = JsonSerializer.Deserialize<LoanProductPolicyPayload>(snapshotJson, JsonOptions)!;
            var member = await membershipService.GetMemberSummaryByIdAsync(loan.MemberId, cancellationToken);
            var treasuryAcct = await treasuryService.GetAccountByIdAsync(cashBankAccountId, cancellationToken);

            var openInstallments = await LoadOpenInstallmentStatesAsync(loan.Id, cancellationToken);
            var alloc = LoanCalculationEngine.AllocatePayment(amt, openInstallments, frozenPolicy.PaymentAllocationOrder);

            // Balanced GL journal splitting Penalty, Interest Income, and Loans Receivable (Principal) accurately!
            var journalLines = new List<JournalLineInput>
            {
                new(treasuryAcct.GlAccountId, null, amt, 0m, MemberId: loan.MemberId, LoanId: loan.Id, Memo: $"Loan payment {loan.LoanNo}")
            };

            if (alloc.TotalPenaltyAllocated > 0m)
            {
                journalLines.Add(new(null, SystemAccountRoles.PenaltyIncome, 0m, alloc.TotalPenaltyAllocated, MemberId: loan.MemberId, LoanId: loan.Id, Memo: $"Penalty payment {loan.LoanNo}"));
            }

            if (alloc.TotalInterestAllocated > 0m)
            {
                journalLines.Add(new(null, SystemAccountRoles.InterestIncomeLoans, 0m, alloc.TotalInterestAllocated, MemberId: loan.MemberId, LoanId: loan.Id, Memo: $"Interest payment {loan.LoanNo}"));
            }

            if (alloc.TotalPrincipalAllocated > 0m)
            {
                journalLines.Add(new(null, SystemAccountRoles.LoansReceivable, 0m, alloc.TotalPrincipalAllocated, MemberId: loan.MemberId, LoanId: loan.Id, Memo: $"Principal payment {loan.LoanNo}"));
            }

            var paymentId = Guid.NewGuid();
            var eventId = $"PAY-{paymentId}";
            if (!string.IsNullOrWhiteSpace(orRef))
            {
                await serialRegistry.RegisterPhysicalSerialInActiveTxAsync(
                    PhysicalSerialTypes.BirOr, orRef, "Lending", eventId, cancellationToken);
            }

            var jv = await accountingGl.PostOperationalEntryInActiveTxAsync(new PostJournalCommand(
                businessDate,
                $"Loan payment for {loan.LoanNo} ({member.MemberCode}): Prin {alloc.TotalPrincipalAllocated:N2}, Int {alloc.TotalInterestAllocated:N2}, Pen {alloc.TotalPenaltyAllocated:N2}",
                "Lending",
                "LoanPayment",
                eventId,
                journalLines), cancellationToken);

            await treasuryService.RecordMovementInActiveTxAsync(new RecordTreasuryMovementCommand(
                cashBankAccountId, businessDate, "RECEIPT", amt, member.FullName, "Lending", eventId,
                MemberId: loan.MemberId, OrCvRef: orRef, JournalEntryId: jv.Id), cancellationToken);

            var payRefNo = await GeneratePaymentRefAsync(businessDate, cancellationToken);
            var now = clock.UtcNow;

            await using (var payCmd = unitOfWork.Connection.CreateCommand())
            {
                payCmd.Transaction = unitOfWork.CurrentTransaction;
                payCmd.CommandText = """
                    INSERT INTO lending.loan_payments
                        (id, reference_no, loan_id, member_id, cash_bank_account_id, business_date,
                         amount_received, penalty_allocated, interest_allocated, principal_allocated,
                         or_ref, journal_entry_id, recorded_by_user_id, recorded_at_utc)
                    VALUES
                        (@id, @refno, @lid, @mid, @cbid, @bdate,
                         @amt, @pen, @intr, @prin,
                         @orref, @jeid, @uid, @now);
                    """;
                payCmd.Parameters.AddWithValue("id", paymentId);
                payCmd.Parameters.AddWithValue("refno", payRefNo);
                payCmd.Parameters.AddWithValue("lid", loan.Id);
                payCmd.Parameters.AddWithValue("mid", loan.MemberId);
                payCmd.Parameters.AddWithValue("cbid", cashBankAccountId);
                payCmd.Parameters.AddWithValue("bdate", businessDate);
                payCmd.Parameters.AddWithValue("amt", amt);
                payCmd.Parameters.AddWithValue("pen", alloc.TotalPenaltyAllocated);
                payCmd.Parameters.AddWithValue("intr", alloc.TotalInterestAllocated);
                payCmd.Parameters.AddWithValue("prin", alloc.TotalPrincipalAllocated);
                payCmd.Parameters.AddWithValue("orref", (object?)orRef?.Trim() ?? DBNull.Value);
                payCmd.Parameters.AddWithValue("jeid", jv.Id);
                payCmd.Parameters.AddWithValue("uid", actor.UserId);
                payCmd.Parameters.AddWithValue("now", now);
                await payCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            foreach (var slice in alloc.Slices)
            {
                await using (var updInst = unitOfWork.Connection.CreateCommand())
                {
                    updInst.Transaction = unitOfWork.CurrentTransaction;
                    updInst.CommandText = """
                        UPDATE lending.loan_installments
                        SET penalty_paid = penalty_paid + @pen,
                            interest_paid = interest_paid + @intr,
                            principal_paid = principal_paid + @prin
                        WHERE id = @iid;
                        """;
                    updInst.Parameters.AddWithValue("pen", slice.PenaltyPaid);
                    updInst.Parameters.AddWithValue("intr", slice.InterestPaid);
                    updInst.Parameters.AddWithValue("prin", slice.PrincipalPaid);
                    updInst.Parameters.AddWithValue("iid", slice.InstallmentId);
                    await updInst.ExecuteNonQueryAsync(cancellationToken);
                }

                await using var allocCmd = unitOfWork.Connection.CreateCommand();
                allocCmd.Transaction = unitOfWork.CurrentTransaction;
                allocCmd.CommandText = """
                    INSERT INTO lending.loan_payment_allocations
                        (id, payment_id, installment_id, penalty_paid, interest_paid, principal_paid)
                    VALUES
                        (@id, @pid, @iid, @pen, @intr, @prin);
                    """;
                allocCmd.Parameters.AddWithValue("id", Guid.NewGuid());
                allocCmd.Parameters.AddWithValue("pid", paymentId);
                allocCmd.Parameters.AddWithValue("iid", slice.InstallmentId);
                allocCmd.Parameters.AddWithValue("pen", slice.PenaltyPaid);
                allocCmd.Parameters.AddWithValue("intr", slice.InterestPaid);
                allocCmd.Parameters.AddWithValue("prin", slice.PrincipalPaid);
                await allocCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            var nextRemainingPrincipal = loan.RemainingPrincipal - alloc.TotalPrincipalAllocated;
            var remainingAfter = await LoadOpenInstallmentStatesAsync(loan.Id, cancellationToken);
            var isFullySettled = nextRemainingPrincipal == 0m &&
                                 remainingAfter.All(i => i.UnpaidPenalty == 0m && i.UnpaidInterest == 0m && i.UnpaidPrincipal == 0m);
            var nextStatus = isFullySettled ? LoanStatuses.PaidOff : loan.Status;

            await using (var updLoan = unitOfWork.Connection.CreateCommand())
            {
                updLoan.Transaction = unitOfWork.CurrentTransaction;
                updLoan.CommandText = "UPDATE lending.loans SET remaining_principal = @rem, status = @st, updated_at_utc = @now WHERE id = @id;";
                updLoan.Parameters.AddWithValue("rem", nextRemainingPrincipal);
                updLoan.Parameters.AddWithValue("st", nextStatus);
                updLoan.Parameters.AddWithValue("now", now);
                updLoan.Parameters.AddWithValue("id", loan.Id);
                await updLoan.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Lending",
                "RecordLoanPayment",
                "LoanPayment",
                paymentId.ToString(),
                $"Posted payment {payRefNo} on {loan.LoanNo}: {amt:N2} (Pen {alloc.TotalPenaltyAllocated:N2}, Int {alloc.TotalInterestAllocated:N2}, Prin {alloc.TotalPrincipalAllocated:N2}; Rem Prin {nextRemainingPrincipal:N2}; JV {jv.VoucherNo}).",
                ReferenceNo: orRef ?? payRefNo), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return new LoanPaymentDto(
                paymentId, payRefNo, loan.Id, loan.MemberId, cashBankAccountId, businessDate,
                amt, alloc.TotalPenaltyAllocated, alloc.TotalInterestAllocated, alloc.TotalPrincipalAllocated,
                orRef?.Trim(), jv.Id, now);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<EarlyPayoffQuoteDto> GetEarlyPayoffQuoteAsync(Guid loanId, DateOnly payoffDate, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);
        var (loan, snapshotJson, _) = await ReadLoanWithSnapshotAsync(loanId, cancellationToken);
        if (loan.Status is not (LoanStatuses.Active or LoanStatuses.PastDue or LoanStatuses.Restructured or LoanStatuses.UnderCollection))
        {
            throw new DomainRuleException("LOAN_NOT_PAYABLE", $"Loan '{loan.LoanNo}' is in status '{loan.Status}' and cannot be quoted for early payoff.");
        }

        var frozenPolicy = JsonSerializer.Deserialize<LoanProductPolicyPayload>(snapshotJson, JsonOptions)!;
        var openInstallments = await LoadPayoffInstallmentStatesAsync(loan.Id, forUpdate: false, cancellationToken);
        var boundaryStart = await ResolvePayoffBoundaryStartDateAsync(loan, cancellationToken);
        return ComputeEarlyPayoffQuote(loan, frozenPolicy, openInstallments, boundaryStart, payoffDate).Quote;
    }

    public async Task<LoanPaymentDto> SettleEarlyFullPayoffAsync(
        Guid loanId,
        Guid cashBankAccountId,
        DateOnly payoffDate,
        string? orRef,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.Cashier, CooperativeRoles.LoanOfficer, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        await tenancyService.RequireModuleEnabledAsync("Lending", cancellationToken);

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var (loan, snapshotJson, _) = await LockLoanForUpdateAsync(loanId, cancellationToken);
            if (loan.Status is not (LoanStatuses.Active or LoanStatuses.PastDue or LoanStatuses.Restructured or LoanStatuses.UnderCollection))
            {
                throw new DomainRuleException("LOAN_NOT_PAYABLE", $"Loan '{loan.LoanNo}' is in status '{loan.Status}' and cannot accept early full payoff.");
            }

            var frozenPolicy = JsonSerializer.Deserialize<LoanProductPolicyPayload>(snapshotJson, JsonOptions)!;
            var member = await membershipService.GetMemberSummaryByIdAsync(loan.MemberId, cancellationToken);
            var treasuryAcct = await treasuryService.GetAccountByIdAsync(cashBankAccountId, cancellationToken);
            var openInstallments = await LoadPayoffInstallmentStatesAsync(loan.Id, forUpdate: true, cancellationToken);
            var boundaryStart = await ResolvePayoffBoundaryStartDateAsync(loan, cancellationToken);
            var (quote, perInstallment) = ComputeEarlyPayoffQuote(loan, frozenPolicy, openInstallments, boundaryStart, payoffDate);

            if (quote.TotalPayoffAmount <= 0m)
            {
                throw new DomainRuleException("LOAN_ALREADY_SETTLED", $"Loan '{loan.LoanNo}' has zero payoff balance.");
            }

            var journalLines = new List<JournalLineInput>
            {
                new(treasuryAcct.GlAccountId, null, quote.TotalPayoffAmount, 0m, MemberId: loan.MemberId, LoanId: loan.Id, Memo: $"Early full payoff {loan.LoanNo}")
            };
            if (quote.UnpaidPenalties > 0m)
            {
                journalLines.Add(new(null, SystemAccountRoles.PenaltyIncome, 0m, quote.UnpaidPenalties, MemberId: loan.MemberId, LoanId: loan.Id, Memo: $"Payoff penalties {loan.LoanNo}"));
            }
            if (quote.AccruedInterestDue > 0m)
            {
                journalLines.Add(new(null, SystemAccountRoles.InterestIncomeLoans, 0m, quote.AccruedInterestDue, MemberId: loan.MemberId, LoanId: loan.Id, Memo: $"Payoff accrued interest {loan.LoanNo}"));
            }
            if (quote.RemainingPrincipal > 0m)
            {
                journalLines.Add(new(null, SystemAccountRoles.LoansReceivable, 0m, quote.RemainingPrincipal, MemberId: loan.MemberId, LoanId: loan.Id, Memo: $"Payoff principal {loan.LoanNo}"));
            }

            var paymentId = Guid.NewGuid();
            var eventId = $"PAY-{paymentId}";
            if (!string.IsNullOrWhiteSpace(orRef))
            {
                await serialRegistry.RegisterPhysicalSerialInActiveTxAsync(
                    PhysicalSerialTypes.BirOr, orRef, "Lending", eventId, cancellationToken);
            }

            var jv = await accountingGl.PostOperationalEntryInActiveTxAsync(new PostJournalCommand(
                payoffDate,
                $"Early full payoff {loan.LoanNo} ({member.MemberCode}, {quote.EarlyPayoffMode}): Prin {quote.RemainingPrincipal:N2}, Int {quote.AccruedInterestDue:N2}, Rebated {quote.UnearnedInterestRebated:N2}, Pen {quote.UnpaidPenalties:N2}",
                "Lending",
                "LoanEarlyPayoff",
                eventId,
                journalLines), cancellationToken);

            await treasuryService.RecordMovementInActiveTxAsync(new RecordTreasuryMovementCommand(
                cashBankAccountId, payoffDate, "RECEIPT", quote.TotalPayoffAmount, member.FullName, "Lending", eventId,
                MemberId: loan.MemberId, OrCvRef: orRef, JournalEntryId: jv.Id), cancellationToken);

            var payRefNo = await GeneratePaymentRefAsync(payoffDate, cancellationToken);
            var now = clock.UtcNow;

            await using (var payCmd = unitOfWork.Connection.CreateCommand())
            {
                payCmd.Transaction = unitOfWork.CurrentTransaction;
                payCmd.CommandText = """
                    INSERT INTO lending.loan_payments
                        (id, reference_no, loan_id, member_id, cash_bank_account_id, business_date,
                         amount_received, penalty_allocated, interest_allocated, principal_allocated,
                         or_ref, journal_entry_id, recorded_by_user_id, recorded_at_utc)
                    VALUES
                        (@id, @refno, @lid, @mid, @cbid, @bdate,
                         @amt, @pen, @intr, @prin,
                         @orref, @jeid, @uid, @now);
                    """;
                payCmd.Parameters.AddWithValue("id", paymentId);
                payCmd.Parameters.AddWithValue("refno", payRefNo);
                payCmd.Parameters.AddWithValue("lid", loan.Id);
                payCmd.Parameters.AddWithValue("mid", loan.MemberId);
                payCmd.Parameters.AddWithValue("cbid", cashBankAccountId);
                payCmd.Parameters.AddWithValue("bdate", payoffDate);
                payCmd.Parameters.AddWithValue("amt", quote.TotalPayoffAmount);
                payCmd.Parameters.AddWithValue("pen", quote.UnpaidPenalties);
                payCmd.Parameters.AddWithValue("intr", quote.AccruedInterestDue);
                payCmd.Parameters.AddWithValue("prin", quote.RemainingPrincipal);
                payCmd.Parameters.AddWithValue("orref", (object?)orRef?.Trim() ?? DBNull.Value);
                payCmd.Parameters.AddWithValue("jeid", jv.Id);
                payCmd.Parameters.AddWithValue("uid", actor.UserId);
                payCmd.Parameters.AddWithValue("now", now);
                await payCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            foreach (var row in perInstallment)
            {
                await using (var updInst = unitOfWork.Connection.CreateCommand())
                {
                    updInst.Transaction = unitOfWork.CurrentTransaction;
                    updInst.CommandText = """
                        UPDATE lending.loan_installments
                        SET penalty_paid = penalty_paid + @pen,
                            interest_due = interest_due - @rebate,
                            interest_paid = interest_paid + @intr,
                            principal_paid = principal_paid + @prin
                        WHERE id = @iid;
                        """;
                    updInst.Parameters.AddWithValue("pen", row.PenaltyPaid);
                    updInst.Parameters.AddWithValue("rebate", row.InterestRebated);
                    updInst.Parameters.AddWithValue("intr", row.InterestPaid);
                    updInst.Parameters.AddWithValue("prin", row.PrincipalPaid);
                    updInst.Parameters.AddWithValue("iid", row.InstallmentId);
                    await updInst.ExecuteNonQueryAsync(cancellationToken);
                }

                if (row.PenaltyPaid > 0m || row.InterestPaid > 0m || row.InterestRebated > 0m || row.PrincipalPaid > 0m)
                {
                    await using var allocCmd = unitOfWork.Connection.CreateCommand();
                    allocCmd.Transaction = unitOfWork.CurrentTransaction;
                    allocCmd.CommandText = """
                        INSERT INTO lending.loan_payment_allocations
                            (id, payment_id, installment_id, penalty_paid, interest_paid, interest_rebated, principal_paid)
                        VALUES
                            (@id, @pid, @iid, @pen, @intr, @reb, @prin);
                        """;
                    allocCmd.Parameters.AddWithValue("id", Guid.NewGuid());
                    allocCmd.Parameters.AddWithValue("pid", paymentId);
                    allocCmd.Parameters.AddWithValue("iid", row.InstallmentId);
                    allocCmd.Parameters.AddWithValue("pen", row.PenaltyPaid);
                    allocCmd.Parameters.AddWithValue("intr", row.InterestPaid);
                    allocCmd.Parameters.AddWithValue("reb", row.InterestRebated);
                    allocCmd.Parameters.AddWithValue("prin", row.PrincipalPaid);
                    await allocCmd.ExecuteNonQueryAsync(cancellationToken);
                }
            }

            // Cancel any pending suggested penalties on paid-off loan
            await using (var cancelPen = unitOfWork.Connection.CreateCommand())
            {
                cancelPen.Transaction = unitOfWork.CurrentTransaction;
                cancelPen.CommandText = """
                    UPDATE lending.loan_penalty_reviews
                    SET status = 'REJECTED', approved_amount = 0, reason = 'Cancelled upon early full payoff', approved_by_user_id = @uid, decided_at_utc = @now
                    WHERE loan_id = @lid AND status = 'SUGGESTED';
                    """;
                cancelPen.Parameters.AddWithValue("uid", actor.UserId);
                cancelPen.Parameters.AddWithValue("now", now);
                cancelPen.Parameters.AddWithValue("lid", loan.Id);
                await cancelPen.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var updLoan = unitOfWork.Connection.CreateCommand())
            {
                updLoan.Transaction = unitOfWork.CurrentTransaction;
                updLoan.CommandText = "UPDATE lending.loans SET remaining_principal = 0, status = 'PAID_OFF', updated_at_utc = @now WHERE id = @id;";
                updLoan.Parameters.AddWithValue("now", now);
                updLoan.Parameters.AddWithValue("id", loan.Id);
                await updLoan.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Lending",
                "EarlyFullLoanPayoff",
                "LoanPayment",
                paymentId.ToString(),
                $"Settled early full payoff {payRefNo} on {loan.LoanNo} ({quote.EarlyPayoffMode}): Total {quote.TotalPayoffAmount:N2}, Rebated Interest {quote.UnearnedInterestRebated:N2} (JV {jv.VoucherNo}).",
                ReferenceNo: orRef ?? payRefNo), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return new LoanPaymentDto(
                paymentId, payRefNo, loan.Id, loan.MemberId, cashBankAccountId, payoffDate,
                quote.TotalPayoffAmount, quote.UnpaidPenalties, quote.AccruedInterestDue, quote.RemainingPrincipal,
                orRef?.Trim(), jv.Id, now);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<LoanDto> MarkLoanUnderCollectionAsync(Guid loanId, string? notes, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.LoanOfficer, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        await tenancyService.RequireModuleEnabledAsync("Lending", cancellationToken);
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var (loan, _, _) = await LockLoanForUpdateAsync(loanId, cancellationToken);
            if (loan.Status is not (LoanStatuses.Active or LoanStatuses.PastDue or LoanStatuses.Restructured))
            {
                throw new DomainRuleException("INVALID_LOAN_STATUS", $"Loan '{loan.LoanNo}' in status '{loan.Status}' cannot be moved to UNDER_COLLECTION.");
            }

            var today = clock.BusinessDate;
            await using (var cmd = unitOfWork.Connection.CreateCommand())
            {
                cmd.Transaction = unitOfWork.CurrentTransaction;
                cmd.CommandText = """
                    UPDATE lending.loans
                    SET status = 'UNDER_COLLECTION',
                        last_follow_up_date = @fdate,
                        follow_up_notes = COALESCE(@notes, follow_up_notes),
                        updated_at_utc = @now
                    WHERE id = @id;
                    """;
                cmd.Parameters.AddWithValue("fdate", today);
                cmd.Parameters.AddWithValue("notes", (object?)notes?.Trim() ?? DBNull.Value);
                cmd.Parameters.AddWithValue("now", clock.UtcNow);
                cmd.Parameters.AddWithValue("id", loan.Id);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Lending",
                "MarkLoanUnderCollection",
                "Loan",
                loan.Id.ToString(),
                $"Moved loan {loan.LoanNo} to UNDER_COLLECTION by {actor.Username}. Notes: {notes?.Trim() ?? "Collection follow-up initiated"}.",
                ReferenceNo: loan.LoanNo), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return loan with { Status = LoanStatuses.UnderCollection, LastFollowUpDate = today, FollowUpNotes = notes?.Trim() ?? loan.FollowUpNotes };
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<LoanDto> UpdateLoanFollowUpAsync(Guid loanId, DateOnly followUpDate, string notes, CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.LoanOfficer, CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireModuleEnabledAsync("Lending", cancellationToken);
        if (string.IsNullOrWhiteSpace(notes))
        {
            throw new DomainRuleException("FOLLOW_UP_NOTES_REQUIRED", "Collection follow-up notes are required.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var (loan, _, _) = await LockLoanForUpdateAsync(loanId, cancellationToken);
            await using (var cmd = unitOfWork.Connection.CreateCommand())
            {
                cmd.Transaction = unitOfWork.CurrentTransaction;
                cmd.CommandText = "UPDATE lending.loans SET last_follow_up_date = @fdate, follow_up_notes = @notes, updated_at_utc = @now WHERE id = @id;";
                cmd.Parameters.AddWithValue("fdate", followUpDate);
                cmd.Parameters.AddWithValue("notes", notes.Trim());
                cmd.Parameters.AddWithValue("now", clock.UtcNow);
                cmd.Parameters.AddWithValue("id", loan.Id);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Lending",
                "UpdateLoanFollowUp",
                "Loan",
                loan.Id.ToString(),
                $"Updated collection follow-up on {loan.LoanNo} ({followUpDate:yyyy-MM-dd}): {notes.Trim()}",
                ReferenceNo: loan.LoanNo), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return loan with { LastFollowUpDate = followUpDate, FollowUpNotes = notes.Trim() };
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<LoanDto> WriteOffLoanAsync(
        Guid loanId,
        DateOnly businessDate,
        string boardResolutionRef,
        string reason,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        await tenancyService.RequireModuleEnabledAsync("Lending", cancellationToken);
        if (string.IsNullOrWhiteSpace(boardResolutionRef))
        {
            throw new DomainRuleException("BOARD_RESOLUTION_REQUIRED", "Loan write-off requires a Board Resolution Reference.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new DomainRuleException("WRITE_OFF_REASON_REQUIRED", "Loan write-off reason is required.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var (loan, _, _) = await LockLoanForUpdateAsync(loanId, cancellationToken);
            if (loan.Status is not (LoanStatuses.Active or LoanStatuses.PastDue or LoanStatuses.Restructured or LoanStatuses.UnderCollection))
            {
                throw new DomainRuleException("LOAN_NOT_WRITABLE_OFF", $"Loan '{loan.LoanNo}' in status '{loan.Status}' cannot be written off.");
            }

            if (loan.RemainingPrincipal <= 0m)
            {
                throw new DomainRuleException("ZERO_BALANCE_WRITE_OFF", $"Loan '{loan.LoanNo}' has zero remaining principal.");
            }

            var member = await membershipService.GetMemberSummaryByIdAsync(loan.MemberId, cancellationToken);
            var eventId = $"WO-{loan.Id}";
            var jv = await accountingGl.PostOperationalEntryInActiveTxAsync(new PostJournalCommand(
                businessDate,
                $"Board-approved loan write-off {loan.LoanNo} ({member.MemberCode}, BR {boardResolutionRef.Trim()}): {reason.Trim()}",
                "Lending",
                "LoanWriteOff",
                eventId,
                [
                    new JournalLineInput(null, SystemAccountRoles.BadDebtExpense, loan.RemainingPrincipal, 0m, MemberId: loan.MemberId, LoanId: loan.Id, Memo: $"Loan write-off {loan.LoanNo}"),
                    new JournalLineInput(null, SystemAccountRoles.LoansReceivable, 0m, loan.RemainingPrincipal, MemberId: loan.MemberId, LoanId: loan.Id, Memo: $"Derecognize Loans Receivable {loan.LoanNo}")
                ],
                ForcePosted: true), cancellationToken);

            var now = clock.UtcNow;
            await using (var supCmd = unitOfWork.Connection.CreateCommand())
            {
                supCmd.Transaction = unitOfWork.CurrentTransaction;
                supCmd.CommandText = "UPDATE lending.loan_installments SET is_superseded = TRUE WHERE loan_id = @lid AND is_superseded = FALSE;";
                supCmd.Parameters.AddWithValue("lid", loan.Id);
                await supCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var penCmd = unitOfWork.Connection.CreateCommand())
            {
                penCmd.Transaction = unitOfWork.CurrentTransaction;
                penCmd.CommandText = """
                    UPDATE lending.loan_penalty_reviews
                    SET status = 'REJECTED', approved_amount = 0, reason = 'Cancelled upon Board-approved write-off', approved_by_user_id = @uid, decided_at_utc = @now
                    WHERE loan_id = @lid AND status = 'SUGGESTED';
                    """;
                penCmd.Parameters.AddWithValue("uid", actor.UserId);
                penCmd.Parameters.AddWithValue("now", now);
                penCmd.Parameters.AddWithValue("lid", loan.Id);
                await penCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var updCmd = unitOfWork.Connection.CreateCommand())
            {
                updCmd.Transaction = unitOfWork.CurrentTransaction;
                updCmd.CommandText = """
                    UPDATE lending.loans
                    SET status = 'WRITTEN_OFF',
                        remaining_principal = 0,
                        last_follow_up_date = @bdate,
                        follow_up_notes = @notes,
                        updated_at_utc = @now
                    WHERE id = @id;
                    """;
                updCmd.Parameters.AddWithValue("bdate", businessDate);
                updCmd.Parameters.AddWithValue("notes", $"Written off under {boardResolutionRef.Trim()}: {reason.Trim()}");
                updCmd.Parameters.AddWithValue("now", now);
                updCmd.Parameters.AddWithValue("id", loan.Id);
                await updCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Lending",
                "WriteOffLoan",
                "Loan",
                loan.Id.ToString(),
                $"Written off loan {loan.LoanNo} ({loan.RemainingPrincipal:N2}) under {boardResolutionRef.Trim()} (JV {jv.VoucherNo}).",
                ReferenceNo: loan.LoanNo,
                BoardResolutionRef: boardResolutionRef.Trim()), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return loan with { Status = LoanStatuses.WrittenOff, RemainingPrincipal = 0m, LastFollowUpDate = businessDate };
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<LoanPaymentReversalRequestDto> RequestLoanPaymentReversalAsync(
        Guid loanId,
        Guid paymentId,
        DateOnly businessDate,
        string reason,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.LoanOfficer, CooperativeRoles.Cashier, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        await tenancyService.RequireModuleEnabledAsync("Lending", cancellationToken);
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 4)
        {
            throw new DomainRuleException("REVERSAL_REASON_REQUIRED", "A documented reversal reason (min 4 characters) is required.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var (loan, _, _) = await LockLoanForUpdateAsync(loanId, cancellationToken);
            await EnsureLoanPaymentReversibleInActiveTxAsync(loan, paymentId, cancellationToken);

            var reqId = Guid.NewGuid();
            var now = clock.UtcNow;
            try
            {
                await using var insCmd = unitOfWork.Connection.CreateCommand();
                insCmd.Transaction = unitOfWork.CurrentTransaction;
                insCmd.CommandText = """
                    INSERT INTO lending.loan_payment_reversal_requests
                        (id, payment_id, loan_id, business_date, reason, status, prepared_by_user_id, created_at_utc)
                    VALUES
                        (@id, @pid, @lid, @bdate, @reason, 'PENDING_APPROVAL', @prep, @now);
                    """;
                insCmd.Parameters.AddWithValue("id", reqId);
                insCmd.Parameters.AddWithValue("pid", paymentId);
                insCmd.Parameters.AddWithValue("lid", loan.Id);
                insCmd.Parameters.AddWithValue("bdate", businessDate);
                insCmd.Parameters.AddWithValue("reason", reason.Trim());
                insCmd.Parameters.AddWithValue("prep", actor.UserId);
                insCmd.Parameters.AddWithValue("now", now);
                await insCmd.ExecuteNonQueryAsync(cancellationToken);
            }
            catch (PostgresException ex) when (ex.SqlState == "23505")
            {
                throw new ConflictOperationException("REVERSAL_ALREADY_REQUESTED", "This loan payment already has a pending or approved reversal.");
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Lending",
                "RequestLoanPaymentReversal",
                "LoanPaymentReversal",
                reqId.ToString(),
                $"Requested reversal for payment {paymentId} on loan {loan.LoanNo}: {reason.Trim()}.",
                ReferenceNo: loan.LoanNo), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return new LoanPaymentReversalRequestDto(reqId, paymentId, loan.Id, businessDate, reason.Trim(), "PENDING_APPROVAL", actor.UserId, null, null, now, null);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<LoanPaymentReversalRequestDto> ApproveLoanPaymentReversalAsync(
        Guid loanId,
        Guid paymentId,
        CancellationToken cancellationToken)
    {
        var approver = actorContext.RequireRole(CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        await tenancyService.RequireModuleEnabledAsync("Lending", cancellationToken);

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            // Canonical lock order: Loan -> Treasury -> GL
            var (loan, _, _) = await LockLoanForUpdateAsync(loanId, cancellationToken);
            await EnsureLoanPaymentReversibleInActiveTxAsync(loan, paymentId, cancellationToken);

            LoanPaymentReversalRequestDto revReq;
            await using (var selRev = unitOfWork.Connection.CreateCommand())
            {
                selRev.Transaction = unitOfWork.CurrentTransaction;
                selRev.CommandText = """
                    SELECT id, payment_id, loan_id, business_date, reason, status, prepared_by_user_id,
                           approved_by_user_id, reversal_journal_entry_id, created_at_utc, decided_at_utc
                    FROM lending.loan_payment_reversal_requests
                    WHERE loan_id = @lid AND payment_id = @pid AND status = 'PENDING_APPROVAL'
                    FOR UPDATE;
                    """;
                selRev.Parameters.AddWithValue("lid", loanId);
                selRev.Parameters.AddWithValue("pid", paymentId);
                await using var r = await selRev.ExecuteReaderAsync(cancellationToken);
                if (!await r.ReadAsync(cancellationToken))
                {
                    throw new NotFoundDomainException($"No pending reversal request found for payment '{paymentId}' on loan '{loan.LoanNo}'.");
                }

                revReq = ReadReversalRequest(r);
            }

            var smallBranchOverride = await tenancyService.IsSmallBranchOverrideEnabledAsync(cancellationToken) &&
                                      approver.IsInRole(CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
            if (revReq.PreparedByUserId == approver.UserId && !smallBranchOverride)
            {
                throw new ForbiddenOperationException("Maker-checker violation: coordinated loan payment reversal requires a second distinct approver (Bookkeeper / Branch Head).");
            }

            LoanPaymentDto payment;
            await using (var payCmd = unitOfWork.Connection.CreateCommand())
            {
                payCmd.Transaction = unitOfWork.CurrentTransaction;
                payCmd.CommandText = """
                    SELECT id, reference_no, loan_id, member_id, cash_bank_account_id, business_date,
                           amount_received, penalty_allocated, interest_allocated, principal_allocated,
                           or_ref, journal_entry_id, recorded_at_utc
                    FROM lending.loan_payments
                    WHERE id = @pid AND loan_id = @lid;
                    """;
                payCmd.Parameters.AddWithValue("pid", paymentId);
                payCmd.Parameters.AddWithValue("lid", loanId);
                await using var r = await payCmd.ExecuteReaderAsync(cancellationToken);
                if (!await r.ReadAsync(cancellationToken))
                {
                    throw new NotFoundDomainException($"Payment '{paymentId}' not found.");
                }

                payment = new LoanPaymentDto(
                    r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetGuid(3),
                    r.GetGuid(4), r.GetFieldValue<DateOnly>(5), r.GetDecimal(6),
                    r.GetDecimal(7), r.GetDecimal(8), r.GetDecimal(9),
                    r.IsDBNull(10) ? null : r.GetString(10),
                    r.IsDBNull(11) ? null : r.GetGuid(11),
                    r.GetFieldValue<DateTimeOffset>(12), true);
            }

            // Load payment allocations (including any rebated interest from early full payoff) and restore installments
            var allocations = new List<(Guid InstallmentId, decimal Pen, decimal Intr, decimal Rebate, decimal Prin)>();
            await using (var allocSel = unitOfWork.Connection.CreateCommand())
            {
                allocSel.Transaction = unitOfWork.CurrentTransaction;
                allocSel.CommandText = """
                    SELECT installment_id, penalty_paid, interest_paid, interest_rebated, principal_paid
                    FROM lending.loan_payment_allocations
                    WHERE payment_id = @pid;
                    """;
                allocSel.Parameters.AddWithValue("pid", paymentId);
                await using var r = await allocSel.ExecuteReaderAsync(cancellationToken);
                while (await r.ReadAsync(cancellationToken))
                {
                    allocations.Add((r.GetGuid(0), r.GetDecimal(1), r.GetDecimal(2), r.GetDecimal(3), r.GetDecimal(4)));
                }
            }

            foreach (var a in allocations)
            {
                await using var restoreInst = unitOfWork.Connection.CreateCommand();
                restoreInst.Transaction = unitOfWork.CurrentTransaction;
                restoreInst.CommandText = """
                    UPDATE lending.loan_installments
                    SET penalty_paid = GREATEST(0, penalty_paid - @pen),
                        interest_due = interest_due + @reb,
                        interest_paid = GREATEST(0, interest_paid - @intr),
                        principal_paid = GREATEST(0, principal_paid - @prin)
                    WHERE id = @iid;
                    """;
                restoreInst.Parameters.AddWithValue("pen", a.Pen);
                restoreInst.Parameters.AddWithValue("reb", a.Rebate);
                restoreInst.Parameters.AddWithValue("intr", a.Intr);
                restoreInst.Parameters.AddWithValue("prin", a.Prin);
                restoreInst.Parameters.AddWithValue("iid", a.InstallmentId);
                await restoreInst.ExecuteNonQueryAsync(cancellationToken);
            }

            var restoredPrincipal = loan.RemainingPrincipal + payment.PrincipalAllocated;
            var restoredStatus = loan.Status == LoanStatuses.PaidOff
                ? (loan.RestructureCount > 0 ? LoanStatuses.Restructured : LoanStatuses.Active)
                : loan.Status;
            var now = clock.UtcNow;

            await using (var updLoan = unitOfWork.Connection.CreateCommand())
            {
                updLoan.Transaction = unitOfWork.CurrentTransaction;
                updLoan.CommandText = "UPDATE lending.loans SET remaining_principal = @rem, status = @st, updated_at_utc = @now WHERE id = @id;";
                updLoan.Parameters.AddWithValue("rem", restoredPrincipal);
                updLoan.Parameters.AddWithValue("st", restoredStatus);
                updLoan.Parameters.AddWithValue("now", now);
                updLoan.Parameters.AddWithValue("id", loan.Id);
                await updLoan.ExecuteNonQueryAsync(cancellationToken);
            }

            // Reverse GL journal entry atomically
            if (!payment.JournalEntryId.HasValue)
            {
                throw new DomainRuleException("MISSING_JOURNAL_ENTRY", "Original loan payment is not linked to a posted journal entry.");
            }

            var revJv = await accountingGl.ReverseJournalEntryInActiveTxAsync(
                payment.JournalEntryId.Value, revReq.BusinessDate, revReq.Reason, cancellationToken);

            // Offset Treasury balance with append-only DISBURSEMENT reversal entry
            var member = await membershipService.GetMemberSummaryByIdAsync(loan.MemberId, cancellationToken);
            await treasuryService.RecordMovementInActiveTxAsync(new RecordTreasuryMovementCommand(
                payment.CashBankAccountId, revReq.BusinessDate, "DISBURSEMENT", payment.AmountReceived,
                $"[REVERSAL] {member.FullName}", "Lending", $"REV-PAY-{payment.Id}",
                MemberId: loan.MemberId, OrCvRef: payment.OrRef ?? payment.ReferenceNo, JournalEntryId: revJv.Id), cancellationToken);

            // Permanently burn any linked BIR OR serial as VOIDED (non-reusable)
            await serialRegistry.VoidSerialBySourceInActiveTxAsync("Lending", $"PAY-{payment.Id}", revReq.Reason, cancellationToken);

            await using (var updRev = unitOfWork.Connection.CreateCommand())
            {
                updRev.Transaction = unitOfWork.CurrentTransaction;
                updRev.CommandText = """
                    UPDATE lending.loan_payment_reversal_requests
                    SET status = 'APPROVED', approved_by_user_id = @appr, reversal_journal_entry_id = @jeid, decided_at_utc = @now
                    WHERE id = @id;
                    """;
                updRev.Parameters.AddWithValue("appr", approver.UserId);
                updRev.Parameters.AddWithValue("jeid", revJv.Id);
                updRev.Parameters.AddWithValue("now", now);
                updRev.Parameters.AddWithValue("id", revReq.Id);
                await updRev.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Lending",
                "ApproveLoanPaymentReversal",
                "LoanPaymentReversal",
                revReq.Id.ToString(),
                $"Reversed loan payment {payment.ReferenceNo} ({payment.AmountReceived:N2}) on {loan.LoanNo}; restored principal {restoredPrincipal:N2}; GL reversal {revJv.VoucherNo}; BIR serial voided.",
                ReferenceNo: payment.OrRef ?? payment.ReferenceNo,
                OverrideUsed: revReq.PreparedByUserId == approver.UserId && smallBranchOverride), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return revReq with { Status = "APPROVED", ApprovedByUserId = approver.UserId, ReversalJournalEntryId = revJv.Id, DecidedAtUtc = now };
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<IReadOnlyList<LoanPaymentReversalRequestDto>> ListLoanPaymentReversalsAsync(string? status, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, payment_id, loan_id, business_date, reason, status, prepared_by_user_id,
                   approved_by_user_id, reversal_journal_entry_id, created_at_utc, decided_at_utc
            FROM lending.loan_payment_reversal_requests
            WHERE (@st IS NULL OR status = @st)
            ORDER BY created_at_utc DESC
            LIMIT 200;
            """;
        var st = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();
        cmd.Parameters.Add(new NpgsqlParameter("st", NpgsqlDbType.Text) { Value = (object?)st ?? DBNull.Value });

        var list = new List<LoanPaymentReversalRequestDto>();
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await r.ReadAsync(cancellationToken))
        {
            list.Add(ReadReversalRequest(r));
        }

        return list;
    }

    public async Task<LoanDebtOffsetAllocationResult> ApplyCapitalDebtOffsetInActiveTxAsync(
        Guid loanId,
        decimal offsetAmount,
        DateOnly businessDate,
        CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        var amt = Money.Php(offsetAmount).Amount;
        if (amt <= 0m)
        {
            throw new DomainRuleException("INVALID_OFFSET_AMOUNT", "Debt offset amount must be positive.");
        }

        var (loan, _, _) = await LockLoanForUpdateAsync(loanId, cancellationToken);
        if (loan.Status is not (LoanStatuses.Active or LoanStatuses.PastDue or LoanStatuses.Restructured or LoanStatuses.UnderCollection))
        {
            throw new DomainRuleException("LOAN_NOT_OFFSET_ELIGIBLE", $"Loan '{loan.LoanNo}' in status '{loan.Status}' cannot receive a CBU debt offset.");
        }

        var openInst = await LoadOpenInstallmentStatesAsync(loan.Id, cancellationToken);
        var totalUnpaidPenalties = openInst.Sum(i => i.UnpaidPenalty);
        var totalOverdueInterest = openInst.Where(i => i.DueDate <= businessDate).Sum(i => i.UnpaidInterest);
        var maxOffsettable = totalUnpaidPenalties + totalOverdueInterest + loan.RemainingPrincipal;
        if (amt > maxOffsettable)
        {
            throw new DomainRuleException(
                "OFFSET_EXCEEDS_LOAN_OBLIGATION",
                $"Offset amount {amt:N2} exceeds total settleable obligation {maxOffsettable:N2} (Penalties {totalUnpaidPenalties:N2}, Due Interest {totalOverdueInterest:N2}, Principal {loan.RemainingPrincipal:N2}).");
        }

        var remainingToApply = amt;
        decimal penaltyApplied = 0m, interestApplied = 0m, principalApplied = 0m;

        // Allocate strictly Penalty -> Due Interest (due_date <= businessDate) -> Principal so arrears are never silently stranded!
        foreach (var inst in openInst)
        {
            if (remainingToApply <= 0m) break;
            if (inst.UnpaidPenalty <= 0m) continue;
            var apply = Math.Min(remainingToApply, inst.UnpaidPenalty);
            await using var updInst = unitOfWork.Connection.CreateCommand();
            updInst.Transaction = unitOfWork.CurrentTransaction;
            updInst.CommandText = "UPDATE lending.loan_installments SET penalty_paid = penalty_paid + @p WHERE id = @iid;";
            updInst.Parameters.AddWithValue("p", apply);
            updInst.Parameters.AddWithValue("iid", inst.InstallmentId);
            await updInst.ExecuteNonQueryAsync(cancellationToken);
            penaltyApplied += apply;
            remainingToApply -= apply;
        }

        foreach (var inst in openInst.Where(i => i.DueDate <= businessDate))
        {
            if (remainingToApply <= 0m) break;
            if (inst.UnpaidInterest <= 0m) continue;
            var apply = Math.Min(remainingToApply, inst.UnpaidInterest);
            await using var updInst = unitOfWork.Connection.CreateCommand();
            updInst.Transaction = unitOfWork.CurrentTransaction;
            updInst.CommandText = "UPDATE lending.loan_installments SET interest_paid = interest_paid + @p WHERE id = @iid;";
            updInst.Parameters.AddWithValue("p", apply);
            updInst.Parameters.AddWithValue("iid", inst.InstallmentId);
            await updInst.ExecuteNonQueryAsync(cancellationToken);
            interestApplied += apply;
            remainingToApply -= apply;
        }

        foreach (var inst in openInst)
        {
            if (remainingToApply <= 0m) break;
            if (inst.UnpaidPrincipal <= 0m) continue;
            var apply = Math.Min(remainingToApply, inst.UnpaidPrincipal);
            await using var updInst = unitOfWork.Connection.CreateCommand();
            updInst.Transaction = unitOfWork.CurrentTransaction;
            updInst.CommandText = "UPDATE lending.loan_installments SET principal_paid = principal_paid + @p WHERE id = @iid;";
            updInst.Parameters.AddWithValue("p", apply);
            updInst.Parameters.AddWithValue("iid", inst.InstallmentId);
            await updInst.ExecuteNonQueryAsync(cancellationToken);
            principalApplied += apply;
            remainingToApply -= apply;
        }

        var nextPrincipal = loan.RemainingPrincipal - principalApplied;
        var unpaidPenaltiesAfter = totalUnpaidPenalties - penaltyApplied;
        var unpaidDueInterestAfter = totalOverdueInterest - interestApplied;
        var isFullyExtinguished = nextPrincipal == 0m && unpaidPenaltiesAfter == 0m && unpaidDueInterestAfter == 0m;
        var nextStatus = isFullyExtinguished ? LoanStatuses.PaidOff : loan.Status;
        var now = clock.UtcNow;

        if (isFullyExtinguished)
        {
            await using var supCmd = unitOfWork.Connection.CreateCommand();
            supCmd.Transaction = unitOfWork.CurrentTransaction;
            supCmd.CommandText = "UPDATE lending.loan_installments SET is_superseded = TRUE WHERE loan_id = @lid AND is_superseded = FALSE;";
            supCmd.Parameters.AddWithValue("lid", loan.Id);
            await supCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var updLoan = unitOfWork.Connection.CreateCommand())
        {
            updLoan.Transaction = unitOfWork.CurrentTransaction;
            updLoan.CommandText = "UPDATE lending.loans SET remaining_principal = @rem, status = @st, updated_at_utc = @now WHERE id = @id;";
            updLoan.Parameters.AddWithValue("rem", nextPrincipal);
            updLoan.Parameters.AddWithValue("st", nextStatus);
            updLoan.Parameters.AddWithValue("now", now);
            updLoan.Parameters.AddWithValue("id", loan.Id);
            await updLoan.ExecuteNonQueryAsync(cancellationToken);
        }

        return new LoanDebtOffsetAllocationResult(
            loan with { RemainingPrincipal = nextPrincipal, Status = nextStatus },
            penaltyApplied,
            interestApplied,
            principalApplied);
    }

    public async Task<LoanDto> PostOpeningLoanInActiveTxAsync(
        Guid memberId,
        string loanNo,
        string productCode,
        decimal remainingPrincipal,
        int remainingTermMonths,
        DateOnly cutOffDate,
        Guid journalEntryId,
        CancellationToken cancellationToken,
        decimal? monthlyInterestRateOverride = null)
    {
        var actor = actorContext.RequireAuthenticated();
        var prin = Money.Php(remainingPrincipal).Amount;
        if (prin <= 0m)
        {
            throw new DomainRuleException("INVALID_OPENING_LOAN", "Opening loan remaining principal must be positive.");
        }

        var (policyVersion, policyPayload) = await policyService.GetActiveLoanProductPolicyAsync(productCode, cutOffDate, cancellationToken);
        var effectiveRate = monthlyInterestRateOverride.HasValue && monthlyInterestRateOverride.Value >= 0m
            ? monthlyInterestRateOverride.Value
            : policyPayload.MonthlyInterestRate;
        var effectivePolicy = policyPayload with { MonthlyInterestRate = effectiveRate };
        var loanId = Guid.NewGuid();
        var now = clock.UtcNow;
        var term = Math.Clamp(remainingTermMonths, 1, 120);
        var schedule = LoanCalculationEngine.GenerateSchedule(prin, effectiveRate, term, effectivePolicy.InterestMethod, cutOffDate);
        var snapshotJson = JsonSerializer.Serialize(effectivePolicy, JsonOptions);

        await using (var cmd = unitOfWork.Connection.CreateCommand())
        {
            cmd.Transaction = unitOfWork.CurrentTransaction;
            cmd.CommandText = """
                INSERT INTO lending.loans
                    (id, loan_no, member_id, product_code, policy_version_id, contract_policy_snapshot_jsonb, purpose,
                     principal_amount, service_charge_amount, savings_retention_amount, cbu_retention_amount, net_proceeds_amount,
                     interest_method, monthly_interest_rate, term_months, remaining_principal, restructure_count,
                     status, application_date, release_date, maturity_date, release_cash_bank_account_id, release_journal_entry_id,
                     prepared_by_user_id, approved_by_user_id, created_at_utc, updated_at_utc)
                VALUES
                    (@id, @lno, @mid, @pcode, @pvid, @snap, 'Cut-Off Opening Balance Migration',
                     @prin, 0, 0, 0, @prin,
                     @imeth, @mrate, @term, @prin, 0,
                     'ACTIVE', @cdate, @cdate, @mdate, NULL, @jeid,
                     @uid, @uid, @now, @now);
                """;
            cmd.Parameters.AddWithValue("id", loanId);
            cmd.Parameters.AddWithValue("lno", loanNo.Trim().ToUpperInvariant());
            cmd.Parameters.AddWithValue("mid", memberId);
            cmd.Parameters.AddWithValue("pcode", policyPayload.ProductCode);
            cmd.Parameters.AddWithValue("pvid", policyVersion.Id);
            cmd.Parameters.Add(new NpgsqlParameter("snap", NpgsqlDbType.Jsonb) { Value = snapshotJson });
            cmd.Parameters.AddWithValue("prin", prin);
            cmd.Parameters.AddWithValue("imeth", effectivePolicy.InterestMethod);
            cmd.Parameters.AddWithValue("mrate", effectiveRate);
            cmd.Parameters.AddWithValue("term", term);
            cmd.Parameters.AddWithValue("cdate", cutOffDate);
            cmd.Parameters.AddWithValue("mdate", schedule[^1].DueDate);
            cmd.Parameters.AddWithValue("jeid", journalEntryId);
            cmd.Parameters.AddWithValue("uid", actor.UserId);
            cmd.Parameters.AddWithValue("now", now);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await InsertScheduleVersionAsync(
            loanId, 1, "OPENING_MIGRATION", effectivePolicy.InterestMethod,
            effectiveRate, term, prin, schedule, cancellationToken);

        return await GetLoanByIdAsync(loanId, cancellationToken);
    }

    public async Task<LoanPaymentDto?> FindLoanPaymentByIdAsync(Guid paymentId, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, reference_no, loan_id, member_id, cash_bank_account_id, business_date,
                   amount_received, penalty_allocated, interest_allocated, principal_allocated,
                   or_ref, journal_entry_id, recorded_at_utc,
                   EXISTS (
                       SELECT 1 FROM lending.loan_payment_reversal_requests r
                       WHERE r.payment_id = lending.loan_payments.id AND r.status = 'APPROVED'
                   ) AS is_reversed
            FROM lending.loan_payments
            WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("id", paymentId);
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await r.ReadAsync(cancellationToken))
            return null;

        return new LoanPaymentDto(
            r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetGuid(3), r.GetGuid(4),
            r.GetFieldValue<DateOnly>(5), r.GetDecimal(6), r.GetDecimal(7), r.GetDecimal(8), r.GetDecimal(9),
            r.IsDBNull(10) ? null : r.GetString(10),
            r.IsDBNull(11) ? null : r.GetGuid(11),
            r.GetFieldValue<DateTimeOffset>(12),
            r.GetBoolean(13));
    }

    public async Task<LoanDto> GetLoanByIdAsync(Guid loanId, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, loan_no, member_id, product_code, policy_version_id, purpose,
                   principal_amount, service_charge_amount, savings_retention_amount, cbu_retention_amount, net_proceeds_amount,
                   interest_method, monthly_interest_rate, term_months, remaining_principal, restructure_count,
                   status, application_date, release_date, maturity_date, release_journal_entry_id, created_at_utc,
                   pn_ref, co_makers_jsonb::text, collateral_notes, payment_method, other_charges, last_follow_up_date, follow_up_notes
            FROM lending.loans
            WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("id", loanId);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new NotFoundDomainException($"Loan '{loanId}' was not found.");
        }

        return ReadLoan(reader);
    }

    public async Task<IReadOnlyList<LoanDto>> ListLoansAsync(Guid? memberId, string? status, CancellationToken cancellationToken)
    {
        var (items, _) = await ListLoansPagedAsync(memberId, status, search: null, page: 1, pageSize: 200, cancellationToken);
        return items;
    }

    public async Task<(IReadOnlyList<LoanDto> Items, int TotalCount)> ListLoansPagedAsync(
        Guid? memberId,
        string? status,
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);

        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 1000);
        var offset = (safePage - 1) * safeSize;
        var st = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();
        var s = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        var likeVal = s is null ? null : $"%{s}%";

        int totalCount;
        await using (var countCmd = unitOfWork.Connection.CreateCommand())
        {
            countCmd.Transaction = unitOfWork.CurrentTransaction;
            countCmd.CommandText = """
                SELECT COUNT(*)
                FROM lending.loans
                WHERE (@mid IS NULL OR member_id = @mid)
                  AND (@st IS NULL OR status = @st)
                  AND (@search IS NULL OR loan_no ILIKE @like OR purpose ILIKE @like OR product_code ILIKE @like OR COALESCE(pn_ref, '') ILIKE @like);
                """;
            countCmd.Parameters.Add(new NpgsqlParameter("mid", NpgsqlDbType.Uuid) { Value = (object?)memberId ?? DBNull.Value });
            countCmd.Parameters.Add(new NpgsqlParameter("st", NpgsqlDbType.Text) { Value = (object?)st ?? DBNull.Value });
            countCmd.Parameters.Add(new NpgsqlParameter("search", NpgsqlDbType.Text) { Value = (object?)s ?? DBNull.Value });
            countCmd.Parameters.Add(new NpgsqlParameter("like", NpgsqlDbType.Text) { Value = (object?)likeVal ?? DBNull.Value });
            totalCount = Convert.ToInt32(await countCmd.ExecuteScalarAsync(cancellationToken));
        }

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, loan_no, member_id, product_code, policy_version_id, purpose,
                   principal_amount, service_charge_amount, savings_retention_amount, cbu_retention_amount, net_proceeds_amount,
                   interest_method, monthly_interest_rate, term_months, remaining_principal, restructure_count,
                   status, application_date, release_date, maturity_date, release_journal_entry_id, created_at_utc,
                   pn_ref, co_makers_jsonb::text, collateral_notes, payment_method, other_charges, last_follow_up_date, follow_up_notes
            FROM lending.loans
            WHERE (@mid IS NULL OR member_id = @mid)
              AND (@st IS NULL OR status = @st)
              AND (@search IS NULL OR loan_no ILIKE @like OR purpose ILIKE @like OR product_code ILIKE @like OR COALESCE(pn_ref, '') ILIKE @like)
            ORDER BY created_at_utc DESC
            LIMIT @lim OFFSET @off;
            """;
        cmd.Parameters.Add(new NpgsqlParameter("mid", NpgsqlDbType.Uuid) { Value = (object?)memberId ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("st", NpgsqlDbType.Text) { Value = (object?)st ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("search", NpgsqlDbType.Text) { Value = (object?)s ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("like", NpgsqlDbType.Text) { Value = (object?)likeVal ?? DBNull.Value });
        cmd.Parameters.AddWithValue("lim", safeSize);
        cmd.Parameters.AddWithValue("off", offset);

        var list = new List<LoanDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(ReadLoan(reader));
        }

        return (list, totalCount);
    }

    public async Task<LoanDashboardStatsDto> GetDashboardStatsAsync(DateOnly asOfDate, CancellationToken cancellationToken)
    {
        actorContext.RequireRole(
            CooperativeRoles.LoanOfficer, CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper,
            CooperativeRoles.BranchHead, CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);
        await unitOfWork.OpenAsync(cancellationToken);

        int activeCount, appliedCount, approvedCount;
        decimal activePrincipal;
        await using (var cmd = unitOfWork.Connection.CreateCommand())
        {
            cmd.Transaction = unitOfWork.CurrentTransaction;
            cmd.CommandText = """
                SELECT COUNT(*) FILTER (WHERE status IN ('ACTIVE', 'PAST_DUE', 'RESTRUCTURED', 'UNDER_COLLECTION')),
                       COALESCE(SUM(remaining_principal) FILTER (WHERE status IN ('ACTIVE', 'PAST_DUE', 'RESTRUCTURED', 'UNDER_COLLECTION')), 0),
                       COUNT(*) FILTER (WHERE status = 'APPLIED'),
                       COUNT(*) FILTER (WHERE status = 'APPROVED')
                FROM lending.loans;
                """;
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
            await r.ReadAsync(cancellationToken);
            activeCount = r.GetInt32(0);
            activePrincipal = r.GetDecimal(1);
            appliedCount = r.GetInt32(2);
            approvedCount = r.GetInt32(3);
        }

        int pastDueCount;
        decimal pastDueTotal;
        await using (var pdCmd = unitOfWork.Connection.CreateCommand())
        {
            pdCmd.Transaction = unitOfWork.CurrentTransaction;
            pdCmd.CommandText = """
                SELECT COUNT(*),
                       COALESCE(SUM((i.principal_due - i.principal_paid) + (i.interest_due - i.interest_paid) + (i.penalty_assessed - i.penalty_paid)), 0)
                FROM lending.loan_installments i
                INNER JOIN lending.loans l ON l.id = i.loan_id
                WHERE l.status IN ('ACTIVE', 'PAST_DUE', 'RESTRUCTURED', 'UNDER_COLLECTION')
                  AND i.is_superseded = FALSE
                  AND i.due_date < @asof
                  AND ((i.principal_due - i.principal_paid) + (i.interest_due - i.interest_paid) + (i.penalty_assessed - i.penalty_paid)) > 0;
                """;
            pdCmd.Parameters.AddWithValue("asof", asOfDate);
            await using var r = await pdCmd.ExecuteReaderAsync(cancellationToken);
            await r.ReadAsync(cancellationToken);
            pastDueCount = r.GetInt32(0);
            pastDueTotal = r.GetDecimal(1);
        }

        int pendingPenalties;
        await using (var penCmd = unitOfWork.Connection.CreateCommand())
        {
            penCmd.Transaction = unitOfWork.CurrentTransaction;
            penCmd.CommandText = "SELECT COUNT(*) FROM lending.loan_penalty_reviews WHERE status = 'SUGGESTED';";
            pendingPenalties = Convert.ToInt32(await penCmd.ExecuteScalarAsync(cancellationToken));
        }

        return new LoanDashboardStatsDto(
            activeCount, activePrincipal, appliedCount, approvedCount,
            pastDueCount, pastDueTotal, pendingPenalties);
    }

    public async Task<IReadOnlyList<LoanInstallmentDto>> GetLoanScheduleAsync(Guid loanId, bool includeSuperseded, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, loan_id, schedule_version_id, installment_no, due_date,
                   principal_due, interest_due, principal_paid, interest_paid,
                   penalty_assessed, penalty_paid, is_superseded
            FROM lending.loan_installments
            WHERE loan_id = @lid AND (@inc = TRUE OR is_superseded = FALSE)
            ORDER BY is_superseded ASC, due_date ASC, installment_no ASC;
            """;
        cmd.Parameters.AddWithValue("lid", loanId);
        cmd.Parameters.AddWithValue("inc", includeSuperseded);

        var list = new List<LoanInstallmentDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new LoanInstallmentDto(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetInt32(3),
                reader.GetFieldValue<DateOnly>(4), reader.GetDecimal(5), reader.GetDecimal(6),
                reader.GetDecimal(7), reader.GetDecimal(8), reader.GetDecimal(9), reader.GetDecimal(10),
                reader.GetBoolean(11)));
        }

        return list;
    }

    public async Task<IReadOnlyList<LoanPaymentDto>> ListLoanPaymentsAsync(Guid loanId, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT p.id, p.reference_no, p.loan_id, p.member_id, p.cash_bank_account_id, p.business_date,
                   p.amount_received, p.penalty_allocated, p.interest_allocated, p.principal_allocated,
                   p.or_ref, p.journal_entry_id, p.recorded_at_utc,
                   EXISTS (
                       SELECT 1 FROM lending.loan_payment_reversal_requests r
                       WHERE r.payment_id = p.id AND r.status = 'APPROVED'
                   ) AS is_reversed
            FROM lending.loan_payments p
            WHERE p.loan_id = @lid
            ORDER BY p.recorded_at_utc DESC;
            """;
        cmd.Parameters.AddWithValue("lid", loanId);

        var list = new List<LoanPaymentDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new LoanPaymentDto(
                reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetGuid(3),
                reader.GetGuid(4), reader.GetFieldValue<DateOnly>(5), reader.GetDecimal(6),
                reader.GetDecimal(7), reader.GetDecimal(8), reader.GetDecimal(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetGuid(11),
                reader.GetFieldValue<DateTimeOffset>(12),
                reader.GetBoolean(13)));
        }

        return list;
    }

    public async Task<decimal> GetMemberTotalLoanInterestPaidAsync(Guid memberId, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT COALESCE(SUM(p.interest_allocated), 0)
            FROM lending.loan_payments p
            WHERE p.member_id = @mid
              AND (@from IS NULL OR p.business_date >= @from)
              AND (@to IS NULL OR p.business_date <= @to)
              AND NOT EXISTS (
                  SELECT 1 FROM lending.loan_payment_reversal_requests r
                  WHERE r.payment_id = p.id AND r.status = 'APPROVED'
              );
            """;
        cmd.Parameters.AddWithValue("mid", memberId);
        cmd.Parameters.Add(new NpgsqlParameter("from", NpgsqlDbType.Date) { Value = (object?)fromDate ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("to", NpgsqlDbType.Date) { Value = (object?)toDate ?? DBNull.Value });
        return Convert.ToDecimal(await cmd.ExecuteScalarAsync(cancellationToken));
    }

    public async Task<int> GetMemberMaxPastDueDaysAsync(Guid memberId, DateOnly asOfDate, CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT COALESCE(MAX(@asof - i.due_date), 0)
            FROM lending.loan_installments i
            INNER JOIN lending.loans l ON l.id = i.loan_id
            WHERE l.member_id = @mid
              AND l.status IN ('ACTIVE', 'PAST_DUE', 'RESTRUCTURED', 'UNDER_COLLECTION')
              AND i.is_superseded = FALSE
              AND i.due_date < @asof
              AND ((i.principal_due - i.principal_paid) + (i.interest_due - i.interest_paid) + (i.penalty_assessed - i.penalty_paid)) > 0;
            """;
        cmd.Parameters.AddWithValue("mid", memberId);
        cmd.Parameters.AddWithValue("asof", asOfDate);
        return Math.Max(0, Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken)));
    }

    public async Task<bool> LoanNumberExistsAsync(string loanNo, CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = "SELECT EXISTS (SELECT 1 FROM lending.loans WHERE loan_no = @lno);";
        cmd.Parameters.AddWithValue("lno", loanNo.Trim().ToUpperInvariant());
        return (bool)(await cmd.ExecuteScalarAsync(cancellationToken) ?? false);
    }

    public async Task<IReadOnlyList<SubledgerParityCheckDto>> ComputeChecksAsync(
        Func<string, Task<decimal>> getGlBalanceByRoleAsync,
        CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT COALESCE(SUM(remaining_principal), 0)
            FROM lending.loans
            WHERE status IN ('ACTIVE', 'PAST_DUE', 'RESTRUCTURED', 'UNDER_COLLECTION');
            """;
        var subledger = Convert.ToDecimal(await cmd.ExecuteScalarAsync(cancellationToken));
        var glBal = await getGlBalanceByRoleAsync(SystemAccountRoles.LoansReceivable);

        return
        [
            new SubledgerParityCheckDto(
                "Lending: Loans Receivable Principal",
                SystemAccountRoles.LoansReceivable,
                subledger,
                glBal,
                subledger - glBal,
                subledger == glBal)
        ];
    }

    internal async Task<(LoanDto Loan, string SnapshotJson, Guid PreparedByUserId)> LockLoanForUpdateAsync(Guid loanId, CancellationToken cancellationToken)
    {
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, loan_no, member_id, product_code, policy_version_id, purpose,
                   principal_amount, service_charge_amount, savings_retention_amount, cbu_retention_amount, net_proceeds_amount,
                   interest_method, monthly_interest_rate, term_months, remaining_principal, restructure_count,
                   status, application_date, release_date, maturity_date, release_journal_entry_id, created_at_utc,
                   pn_ref, co_makers_jsonb::text, collateral_notes, payment_method, other_charges, last_follow_up_date, follow_up_notes,
                   contract_policy_snapshot_jsonb::text, prepared_by_user_id
            FROM lending.loans
            WHERE id = @id
            FOR UPDATE;
            """;
        cmd.Parameters.AddWithValue("id", loanId);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new NotFoundDomainException($"Loan '{loanId}' was not found.");
        }

        return (ReadLoan(reader), reader.GetString(29), reader.GetGuid(30));
    }

    private async Task<(LoanDto Loan, string SnapshotJson, Guid PreparedByUserId)> ReadLoanWithSnapshotAsync(Guid loanId, CancellationToken cancellationToken)
    {
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, loan_no, member_id, product_code, policy_version_id, purpose,
                   principal_amount, service_charge_amount, savings_retention_amount, cbu_retention_amount, net_proceeds_amount,
                   interest_method, monthly_interest_rate, term_months, remaining_principal, restructure_count,
                   status, application_date, release_date, maturity_date, release_journal_entry_id, created_at_utc,
                   pn_ref, co_makers_jsonb::text, collateral_notes, payment_method, other_charges, last_follow_up_date, follow_up_notes,
                   contract_policy_snapshot_jsonb::text, prepared_by_user_id
            FROM lending.loans
            WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("id", loanId);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new NotFoundDomainException($"Loan '{loanId}' was not found.");
        }

        return (ReadLoan(reader), reader.GetString(29), reader.GetGuid(30));
    }

    internal async Task<Guid> InsertScheduleVersionAsync(
        Guid loanId,
        int versionNo,
        string reason,
        string interestMethod,
        decimal monthlyRate,
        int termMonths,
        decimal principalBase,
        IReadOnlyList<ScheduledInstallment> schedule,
        CancellationToken cancellationToken)
    {
        var verId = Guid.NewGuid();
        var now = clock.UtcNow;

        await using (var vCmd = unitOfWork.Connection.CreateCommand())
        {
            vCmd.Transaction = unitOfWork.CurrentTransaction;
            vCmd.CommandText = """
                INSERT INTO lending.loan_schedule_versions
                    (id, loan_id, version_no, schedule_reason, interest_method, monthly_interest_rate, term_months, principal_base, created_at_utc)
                VALUES
                    (@id, @lid, @vno, @reason, @imeth, @mrate, @term, @pbase, @now);
                """;
            vCmd.Parameters.AddWithValue("id", verId);
            vCmd.Parameters.AddWithValue("lid", loanId);
            vCmd.Parameters.AddWithValue("vno", versionNo);
            vCmd.Parameters.AddWithValue("reason", reason);
            vCmd.Parameters.AddWithValue("imeth", interestMethod);
            vCmd.Parameters.AddWithValue("mrate", monthlyRate);
            vCmd.Parameters.AddWithValue("term", termMonths);
            vCmd.Parameters.AddWithValue("pbase", principalBase);
            vCmd.Parameters.AddWithValue("now", now);
            await vCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var row in schedule)
        {
            await using var iCmd = unitOfWork.Connection.CreateCommand();
            iCmd.Transaction = unitOfWork.CurrentTransaction;
            iCmd.CommandText = """
                INSERT INTO lending.loan_installments
                    (id, loan_id, schedule_version_id, installment_no, due_date,
                     principal_due, interest_due, principal_paid, interest_paid,
                     penalty_assessed, penalty_paid, is_superseded)
                VALUES
                    (@id, @lid, @svid, @ino, @ddate, @pdue, @idue, 0, 0, 0, 0, FALSE);
                """;
            iCmd.Parameters.AddWithValue("id", Guid.NewGuid());
            iCmd.Parameters.AddWithValue("lid", loanId);
            iCmd.Parameters.AddWithValue("svid", verId);
            iCmd.Parameters.AddWithValue("ino", row.InstallmentNo);
            iCmd.Parameters.AddWithValue("ddate", row.DueDate);
            iCmd.Parameters.AddWithValue("pdue", row.PrincipalDue);
            iCmd.Parameters.AddWithValue("idue", row.InterestDue);
            await iCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        return verId;
    }

    private async Task<List<InstallmentAllocationState>> LoadOpenInstallmentStatesAsync(Guid loanId, CancellationToken cancellationToken)
    {
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, installment_no, due_date,
                   (penalty_assessed - penalty_paid) AS unpaid_pen,
                   (interest_due - interest_paid) AS unpaid_int,
                   (principal_due - principal_paid) AS unpaid_prin
            FROM lending.loan_installments
            WHERE loan_id = @lid AND is_superseded = FALSE
            ORDER BY due_date ASC, installment_no ASC
            FOR UPDATE;
            """;
        cmd.Parameters.AddWithValue("lid", loanId);

        var list = new List<InstallmentAllocationState>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new InstallmentAllocationState(
                reader.GetGuid(0), reader.GetInt32(1), reader.GetFieldValue<DateOnly>(2),
                reader.GetDecimal(3), reader.GetDecimal(4), reader.GetDecimal(5)));
        }

        return list;
    }

    private async Task<string> GenerateLoanNoAsync(DateOnly date, CancellationToken cancellationToken)
    {
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = "SELECT nextval('lending.loan_no_seq');";
        var seq = Convert.ToInt64(await cmd.ExecuteScalarAsync(cancellationToken));
        return $"LN-{date:yyyy}-{seq:D5}";
    }

    private async Task<string> GeneratePaymentRefAsync(DateOnly date, CancellationToken cancellationToken)
    {
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = "SELECT nextval('lending.loan_pay_seq');";
        var seq = Convert.ToInt64(await cmd.ExecuteScalarAsync(cancellationToken));
        return $"LP-{date:yyyy}-{seq:D6}";
    }

    private async Task<List<InstallmentAllocationState>> LoadOpenInstallmentStatesReadOnlyAsync(Guid loanId, CancellationToken cancellationToken)
    {
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, installment_no, due_date,
                   (penalty_assessed - penalty_paid) AS unpaid_pen,
                   (interest_due - interest_paid) AS unpaid_int,
                   (principal_due - principal_paid) AS unpaid_prin
            FROM lending.loan_installments
            WHERE loan_id = @lid AND is_superseded = FALSE
            ORDER BY due_date ASC, installment_no ASC;
            """;
        cmd.Parameters.AddWithValue("lid", loanId);

        var list = new List<InstallmentAllocationState>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new InstallmentAllocationState(
                reader.GetGuid(0), reader.GetInt32(1), reader.GetFieldValue<DateOnly>(2),
                reader.GetDecimal(3), reader.GetDecimal(4), reader.GetDecimal(5)));
        }

        return list;
    }

    private sealed record PayoffInstallmentState(
        Guid InstallmentId,
        int InstallmentNo,
        DateOnly DueDate,
        decimal UnpaidPenalty,
        decimal InterestDue,
        decimal InterestPaid,
        decimal UnpaidInterest,
        decimal UnpaidPrincipal);

    private sealed record PayoffInstallmentBreakdown(Guid InstallmentId, decimal PenaltyPaid, decimal InterestPaid, decimal InterestRebated, decimal PrincipalPaid);

    private async Task EnsureLoanPaymentReversibleInActiveTxAsync(LoanDto loan, Guid paymentId, CancellationToken cancellationToken)
    {
        if (loan.Status == LoanStatuses.WrittenOff)
        {
            throw new DomainRuleException("WRITTEN_OFF_LOAN_PAYMENT_NOT_REVERSIBLE", $"Loan '{loan.LoanNo}' has been WRITTEN_OFF; payments on written-off loans cannot be reversed without breaking subledger parity.");
        }

        await using (var chkPay = unitOfWork.Connection.CreateCommand())
        {
            chkPay.Transaction = unitOfWork.CurrentTransaction;
            chkPay.CommandText = "SELECT COUNT(*) FROM lending.loan_payments WHERE id = @pid AND loan_id = @lid;";
            chkPay.Parameters.AddWithValue("pid", paymentId);
            chkPay.Parameters.AddWithValue("lid", loan.Id);
            if (Convert.ToInt64(await chkPay.ExecuteScalarAsync(cancellationToken)) == 0)
            {
                throw new NotFoundDomainException($"Payment '{paymentId}' was not found on loan '{loan.LoanNo}'.");
            }
        }

        await using (var chkSup = unitOfWork.Connection.CreateCommand())
        {
            chkSup.Transaction = unitOfWork.CurrentTransaction;
            chkSup.CommandText = """
                SELECT EXISTS (
                    SELECT 1
                    FROM lending.loan_payment_allocations a
                    INNER JOIN lending.loan_installments i ON i.id = a.installment_id
                    WHERE a.payment_id = @pid AND i.is_superseded = TRUE
                );
                """;
            chkSup.Parameters.AddWithValue("pid", paymentId);
            if ((bool)(await chkSup.ExecuteScalarAsync(cancellationToken) ?? false))
            {
                throw new DomainRuleException(
                    "SUPERSEDED_SCHEDULE_PAYMENT_NOT_REVERSIBLE",
                    $"Payment '{paymentId}' on loan '{loan.LoanNo}' was applied to a superseded pre-restructure schedule and cannot be reversed.");
            }
        }
    }

    private async Task<List<PayoffInstallmentState>> LoadPayoffInstallmentStatesAsync(Guid loanId, bool forUpdate, CancellationToken cancellationToken)
    {
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = $"""
            SELECT id, installment_no, due_date,
                   (penalty_assessed - penalty_paid) AS unpaid_pen,
                   interest_due,
                   interest_paid,
                   (interest_due - interest_paid) AS unpaid_int,
                   (principal_due - principal_paid) AS unpaid_prin
            FROM lending.loan_installments
            WHERE loan_id = @lid AND is_superseded = FALSE
            ORDER BY due_date ASC, installment_no ASC
            {(forUpdate ? "FOR UPDATE" : "")};
            """;
        cmd.Parameters.AddWithValue("lid", loanId);

        var list = new List<PayoffInstallmentState>();
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await r.ReadAsync(cancellationToken))
        {
            list.Add(new PayoffInstallmentState(
                r.GetGuid(0), r.GetInt32(1), r.GetFieldValue<DateOnly>(2),
                r.GetDecimal(3), r.GetDecimal(4), r.GetDecimal(5), r.GetDecimal(6), r.GetDecimal(7)));
        }

        return list;
    }

    private async Task<DateOnly> ResolvePayoffBoundaryStartDateAsync(LoanDto loan, CancellationToken cancellationToken)
    {
        if (loan.RestructureCount > 0)
        {
            await using var cmd = unitOfWork.Connection.CreateCommand();
            cmd.Transaction = unitOfWork.CurrentTransaction;
            cmd.CommandText = "SELECT MAX(restructure_date) FROM lending.loan_restructures WHERE loan_id = @lid;";
            cmd.Parameters.AddWithValue("lid", loan.Id);
            var scalar = await cmd.ExecuteScalarAsync(cancellationToken);
            if (scalar is DateOnly restDate) return restDate;
            if (scalar is DateTime dt) return DateOnly.FromDateTime(dt);
        }

        return loan.ReleaseDate ?? loan.ApplicationDate;
    }

    private static (EarlyPayoffQuoteDto Quote, List<PayoffInstallmentBreakdown> Breakdown) ComputeEarlyPayoffQuote(
        LoanDto loan,
        LoanProductPolicyPayload policy,
        IReadOnlyList<PayoffInstallmentState> openInstallments,
        DateOnly initialPeriodStart,
        DateOnly payoffDate)
    {
        var mode = string.IsNullOrWhiteSpace(policy.EarlyPayoffMode)
            ? EarlyPayoffModes.FullScheduledInterest
            : policy.EarlyPayoffMode.Trim().ToUpperInvariant();
        var useRebate = string.Equals(mode, EarlyPayoffModes.ProratedUnearnedRebate, StringComparison.OrdinalIgnoreCase);

        var ordered = openInstallments.OrderBy(i => i.DueDate).ThenBy(i => i.InstallmentNo).ToList();
        var breakdown = new List<PayoffInstallmentBreakdown>(ordered.Count);
        var prevBoundary = initialPeriodStart;

        decimal totalPrincipal = 0m, totalInterest = 0m, totalRebated = 0m, totalPenalties = 0m;
        foreach (var inst in ordered)
        {
            decimal chargedInterest;
            decimal rebatedInterest;
            if (!useRebate || inst.DueDate <= payoffDate)
            {
                chargedInterest = inst.UnpaidInterest;
                rebatedInterest = 0m;
            }
            else if (payoffDate > prevBoundary)
            {
                var periodDays = Math.Max(1, inst.DueDate.DayNumber - prevBoundary.DayNumber);
                var elapsedDays = Math.Clamp(payoffDate.DayNumber - prevBoundary.DayNumber, 0, periodDays);
                var earnedTotal = decimal.Round(inst.InterestDue * elapsedDays / periodDays, 2, MidpointRounding.AwayFromZero);
                chargedInterest = Math.Clamp(earnedTotal - inst.InterestPaid, 0m, inst.UnpaidInterest);
                rebatedInterest = inst.UnpaidInterest - chargedInterest;
            }
            else
            {
                chargedInterest = 0m;
                rebatedInterest = inst.UnpaidInterest;
            }

            prevBoundary = inst.DueDate;
            totalPrincipal += inst.UnpaidPrincipal;
            totalInterest += chargedInterest;
            totalRebated += rebatedInterest;
            totalPenalties += inst.UnpaidPenalty;

            breakdown.Add(new PayoffInstallmentBreakdown(inst.InstallmentId, inst.UnpaidPenalty, chargedInterest, rebatedInterest, inst.UnpaidPrincipal));
        }

        var quote = new EarlyPayoffQuoteDto(
            loan.Id,
            loan.LoanNo,
            payoffDate,
            useRebate ? EarlyPayoffModes.ProratedUnearnedRebate : EarlyPayoffModes.FullScheduledInterest,
            totalPrincipal,
            totalInterest,
            totalRebated,
            totalPenalties,
            totalPrincipal + totalInterest + totalPenalties);

        return (quote, breakdown);
    }

    private static LoanPaymentReversalRequestDto ReadReversalRequest(NpgsqlDataReader r) =>
        new(
            r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetFieldValue<DateOnly>(3),
            r.GetString(4), r.GetString(5), r.GetGuid(6),
            r.IsDBNull(7) ? null : r.GetGuid(7),
            r.IsDBNull(8) ? null : r.GetGuid(8),
            r.GetFieldValue<DateTimeOffset>(9),
            r.IsDBNull(10) ? null : r.GetFieldValue<DateTimeOffset>(10));

    private static LoanDto ReadLoan(NpgsqlDataReader reader)
    {
        IReadOnlyList<string>? coMakers = null;
        if (!reader.IsDBNull(23))
        {
            try
            {
                coMakers = JsonSerializer.Deserialize<List<string>>(reader.GetString(23), JsonOptions);
            }
            catch (JsonException)
            {
                coMakers = null;
            }
        }

        return new LoanDto(
            reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetString(3),
            reader.GetGuid(4), reader.GetString(5), reader.GetDecimal(6), reader.GetDecimal(7),
            reader.GetDecimal(8), reader.GetDecimal(9), reader.GetDecimal(10), reader.GetString(11),
            reader.GetDecimal(12), reader.GetInt32(13), reader.GetDecimal(14), reader.GetInt32(15),
            reader.GetString(16), reader.GetFieldValue<DateOnly>(17),
            reader.IsDBNull(18) ? null : reader.GetFieldValue<DateOnly>(18),
            reader.IsDBNull(19) ? null : reader.GetFieldValue<DateOnly>(19),
            reader.IsDBNull(20) ? null : reader.GetGuid(20),
            reader.GetFieldValue<DateTimeOffset>(21),
            reader.IsDBNull(22) ? null : reader.GetString(22),
            coMakers,
            reader.IsDBNull(24) ? null : reader.GetString(24),
            reader.IsDBNull(25) ? null : reader.GetString(25),
            reader.GetDecimal(26),
            reader.IsDBNull(27) ? null : reader.GetFieldValue<DateOnly>(27),
            reader.IsDBNull(28) ? null : reader.GetString(28));
    }
}
