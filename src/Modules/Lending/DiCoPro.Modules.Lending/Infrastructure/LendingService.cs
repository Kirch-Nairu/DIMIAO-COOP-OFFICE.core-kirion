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
            var loanId = Guid.NewGuid();
            var loanNo = await GenerateLoanNoAsync(appDate, cancellationToken);
            var now = clock.UtcNow;
            var snapshotJson = JsonSerializer.Serialize(policyPayload, JsonOptions);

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
                        (@id, @lno, @mid, @pcode, @pvid, @snap, @purp,
                         @prin, @sc, @sav, @cbu, @net,
                         @imeth, @mrate, @term, @prin, 0,
                         'APPLIED', @adate, NULL, NULL, NULL, NULL,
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
                cmd.Parameters.AddWithValue("prep", actor.UserId);
                cmd.Parameters.AddWithValue("now", now);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Lending",
                "ApplyLoan",
                "Loan",
                loanId.ToString(),
                $"Created loan application {loanNo} for {member.MemberCode}: Principal {breakdown.PrincipalAmount:N2}, Net Proceeds {breakdown.NetProceedsAmount:N2} (Policy v{policyVersion.VersionNo} frozen).",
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

    public async Task<LoanDto> ReleaseLoanAsync(
        Guid loanId,
        Guid cashBankAccountId,
        DateOnly releaseDate,
        string? cvRef,
        CancellationToken cancellationToken)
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
                        updated_at_utc = @now
                    WHERE id = @id;
                    """;
                updCmd.Parameters.AddWithValue("rdate", releaseDate);
                updCmd.Parameters.AddWithValue("mdate", maturityDate);
                updCmd.Parameters.AddWithValue("cbid", cashBankAccountId);
                updCmd.Parameters.AddWithValue("jeid", jv.Id);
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
                ReleaseJournalEntryId = jv.Id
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
            if (loan.Status is not (LoanStatuses.Active or LoanStatuses.PastDue or LoanStatuses.Restructured))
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

    public async Task<LoanDto> PostOpeningLoanInActiveTxAsync(
        Guid memberId,
        string loanNo,
        string productCode,
        decimal remainingPrincipal,
        int remainingTermMonths,
        DateOnly cutOffDate,
        Guid journalEntryId,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireAuthenticated();
        var prin = Money.Php(remainingPrincipal).Amount;
        if (prin <= 0m)
        {
            throw new DomainRuleException("INVALID_OPENING_LOAN", "Opening loan remaining principal must be positive.");
        }

        var (policyVersion, policyPayload) = await policyService.GetActiveLoanProductPolicyAsync(productCode, cutOffDate, cancellationToken);
        var loanId = Guid.NewGuid();
        var now = clock.UtcNow;
        var term = Math.Clamp(remainingTermMonths, 1, 120);
        var schedule = LoanCalculationEngine.GenerateSchedule(prin, policyPayload.MonthlyInterestRate, term, policyPayload.InterestMethod, cutOffDate);
        var snapshotJson = JsonSerializer.Serialize(policyPayload, JsonOptions);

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
            cmd.Parameters.AddWithValue("imeth", policyPayload.InterestMethod);
            cmd.Parameters.AddWithValue("mrate", policyPayload.MonthlyInterestRate);
            cmd.Parameters.AddWithValue("term", term);
            cmd.Parameters.AddWithValue("cdate", cutOffDate);
            cmd.Parameters.AddWithValue("mdate", schedule[^1].DueDate);
            cmd.Parameters.AddWithValue("jeid", journalEntryId);
            cmd.Parameters.AddWithValue("uid", actor.UserId);
            cmd.Parameters.AddWithValue("now", now);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await InsertScheduleVersionAsync(
            loanId, 1, "OPENING_MIGRATION", policyPayload.InterestMethod,
            policyPayload.MonthlyInterestRate, term, prin, schedule, cancellationToken);

        return await GetLoanByIdAsync(loanId, cancellationToken);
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
                   status, application_date, release_date, maturity_date, release_journal_entry_id, created_at_utc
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
                  AND (@search IS NULL OR loan_no ILIKE @like OR purpose ILIKE @like OR product_code ILIKE @like);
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
                   status, application_date, release_date, maturity_date, release_journal_entry_id, created_at_utc
            FROM lending.loans
            WHERE (@mid IS NULL OR member_id = @mid)
              AND (@st IS NULL OR status = @st)
              AND (@search IS NULL OR loan_no ILIKE @like OR purpose ILIKE @like OR product_code ILIKE @like)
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
                SELECT COUNT(*) FILTER (WHERE status IN ('ACTIVE', 'PAST_DUE', 'RESTRUCTURED')),
                       COALESCE(SUM(remaining_principal) FILTER (WHERE status IN ('ACTIVE', 'PAST_DUE', 'RESTRUCTURED')), 0),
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
                WHERE l.status IN ('ACTIVE', 'PAST_DUE', 'RESTRUCTURED')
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
            SELECT id, reference_no, loan_id, member_id, cash_bank_account_id, business_date,
                   amount_received, penalty_allocated, interest_allocated, principal_allocated,
                   or_ref, journal_entry_id, recorded_at_utc
            FROM lending.loan_payments
            WHERE loan_id = @lid
            ORDER BY recorded_at_utc DESC;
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
                reader.GetFieldValue<DateTimeOffset>(12)));
        }

        return list;
    }

    public async Task<decimal> GetMemberTotalLoanInterestPaidAsync(Guid memberId, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT COALESCE(SUM(interest_allocated), 0)
            FROM lending.loan_payments
            WHERE member_id = @mid
              AND (@from IS NULL OR business_date >= @from)
              AND (@to IS NULL OR business_date <= @to);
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
              AND l.status IN ('ACTIVE', 'PAST_DUE', 'RESTRUCTURED')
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
            WHERE status IN ('ACTIVE', 'PAST_DUE', 'RESTRUCTURED');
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

        return (ReadLoan(reader), reader.GetString(22), reader.GetGuid(23));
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

    private static LoanDto ReadLoan(NpgsqlDataReader reader) =>
        new(
            reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetString(3),
            reader.GetGuid(4), reader.GetString(5), reader.GetDecimal(6), reader.GetDecimal(7),
            reader.GetDecimal(8), reader.GetDecimal(9), reader.GetDecimal(10), reader.GetString(11),
            reader.GetDecimal(12), reader.GetInt32(13), reader.GetDecimal(14), reader.GetInt32(15),
            reader.GetString(16), reader.GetFieldValue<DateOnly>(17),
            reader.IsDBNull(18) ? null : reader.GetFieldValue<DateOnly>(18),
            reader.IsDBNull(19) ? null : reader.GetFieldValue<DateOnly>(19),
            reader.IsDBNull(20) ? null : reader.GetGuid(20),
            reader.GetFieldValue<DateTimeOffset>(21));
}
