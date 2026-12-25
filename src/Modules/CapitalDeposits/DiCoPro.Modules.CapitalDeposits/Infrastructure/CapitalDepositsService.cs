using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.AuditPrivacy.Contracts;
using DiCoPro.Modules.CapitalDeposits.Contracts;
using DiCoPro.Modules.CommercialPatronage.Contracts;
using DiCoPro.Modules.Documents.Contracts;
using DiCoPro.Modules.Lending.Contracts;
using DiCoPro.Modules.Membership.Contracts;
using DiCoPro.Modules.PlatformTenancy.Contracts;
using DiCoPro.Modules.PolicyRules.Contracts;
using DiCoPro.Modules.Treasury.Contracts;
using Npgsql;

namespace DiCoPro.Modules.CapitalDeposits.Infrastructure;

public sealed class CapitalDepositsService(
    IUnitOfWork unitOfWork,
    IBusinessClock clock,
    IActorContext actorContext,
    IPlatformTenancyService tenancyService,
    IPolicyRulesService policyService,
    IMembershipService membershipService,
    IMemberLoanObligationLookup loanObligationLookup,
    IMemberTradeArLookup tradeArLookup,
    ITreasuryService treasuryService,
    IAccountingGlService accountingGl,
    IPhysicalSerialRegistryService serialRegistry,
    IAuditPrivacyService auditService) : ICapitalDepositsService, ISubledgerParityProvider
{
    public async Task<CapitalLedgerEntryDto> RecordDepositAsync(
        Guid memberId,
        string accountType,
        Guid cashBankAccountId,
        DateOnly businessDate,
        decimal amount,
        string? orRef,
        string? remarks,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        var normalizedType = NormalizeAccountType(accountType);
        await tenancyService.RequireModuleEnabledAsync(normalizedType == CapitalAccountTypes.Cbu ? "CbuShareCapital" : "Savings", cancellationToken);
        var amt = Money.Php(amount).Amount;
        if (amt <= 0m)
        {
            throw new DomainRuleException("INVALID_DEPOSIT_AMOUNT", "Deposit amount must be positive.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var member = await membershipService.GetMemberSummaryByIdAsync(memberId, cancellationToken);
            if (member.MembershipStatus is MembershipStatuses.Withdrawn or MembershipStatuses.Deceased)
            {
                throw new DomainRuleException(
                    "TERMINATED_MEMBER_DEPOSIT_BLOCKED",
                    $"Cannot post {normalizedType} deposit for member '{member.MemberCode}' with status '{member.MembershipStatus}'.");
            }

            var treasuryAcct = await treasuryService.GetAccountByIdAsync(cashBankAccountId, cancellationToken);
            var (accountId, currentBalance) = await EnsureAndLockAccountAsync(memberId, normalizedType, cancellationToken);

            var eventId = Guid.NewGuid().ToString();
            if (!string.IsNullOrWhiteSpace(orRef))
            {
                await serialRegistry.RegisterPhysicalSerialInActiveTxAsync(
                    PhysicalSerialTypes.BirOr, orRef, "CapitalDeposits", eventId, cancellationToken);
            }

            var glRole = normalizedType == CapitalAccountTypes.Cbu
                ? SystemAccountRoles.MembersShareCapital
                : SystemAccountRoles.MembersSavingsDeposits;

            var desc = string.IsNullOrWhiteSpace(remarks)
                ? $"{normalizedType} deposit by {member.MemberCode} ({member.FullName})"
                : $"{normalizedType} deposit by {member.MemberCode}: {remarks.Trim()}";

            var jv = await accountingGl.PostOperationalEntryInActiveTxAsync(new PostJournalCommand(
                businessDate,
                desc,
                "CapitalDeposits",
                $"{normalizedType}Deposit",
                eventId,
                [
                    new JournalLineInput(treasuryAcct.GlAccountId, null, amt, 0m, MemberId: memberId, Memo: desc),
                    new JournalLineInput(null, glRole, 0m, amt, MemberId: memberId, Memo: desc)
                ]), cancellationToken);

            await treasuryService.RecordMovementInActiveTxAsync(new RecordTreasuryMovementCommand(
                cashBankAccountId, businessDate, "RECEIPT", amt, member.FullName, "CapitalDeposits", eventId,
                MemberId: memberId, OrCvRef: orRef, JournalEntryId: jv.Id), cancellationToken);

            var nextBalance = currentBalance + amt;
            await UpdateAccountBalanceAsync(accountId, nextBalance, cancellationToken);
            var entry = await InsertLedgerEntryAsync(
                accountId, memberId, normalizedType, businessDate, "DEPOSIT", amt, nextBalance,
                orRef, "CapitalDeposits", eventId, jv.Id, actor.UserId, cancellationToken);

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "CapitalDeposits",
                "RecordDeposit",
                "CapitalAccount",
                accountId.ToString(),
                $"Deposited {amt:N2} into {normalizedType} for {member.MemberCode} (New Bal: {nextBalance:N2}, JV {jv.VoucherNo}).",
                ReferenceNo: orRef ?? entry.ReferenceNo), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return entry;
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<WithdrawalRequestDto> RequestWithdrawalAsync(
        Guid memberId,
        string accountType,
        Guid cashBankAccountId,
        DateOnly businessDate,
        decimal amount,
        string? cvRef,
        string reason,
        CancellationToken cancellationToken,
        string? boardResolutionRef = null)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        var normalizedType = NormalizeAccountType(accountType);
        await tenancyService.RequireModuleEnabledAsync(normalizedType == CapitalAccountTypes.Cbu ? "CbuShareCapital" : "Savings", cancellationToken);
        var amt = Money.Php(amount).Amount;
        if (amt <= 0m)
        {
            throw new DomainRuleException("INVALID_WITHDRAWAL_AMOUNT", "Withdrawal amount must be positive.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new DomainRuleException("WITHDRAWAL_REASON_REQUIRED", "Withdrawal reason is required.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var member = await membershipService.GetMemberSummaryByIdAsync(memberId, cancellationToken);
            _ = await treasuryService.GetAccountByIdAsync(cashBankAccountId, cancellationToken);
            var (accountId, currentBalance) = await EnsureAndLockAccountAsync(memberId, normalizedType, cancellationToken);

            await EnforceWithdrawalEligibilityRulesAsync(member, normalizedType, currentBalance, amt, boardResolutionRef, cancellationToken);

            var reqId = Guid.NewGuid();
            var now = clock.UtcNow;

            await using (var cmd = unitOfWork.Connection.CreateCommand())
            {
                cmd.Transaction = unitOfWork.CurrentTransaction;
                cmd.CommandText = """
                    INSERT INTO capital.withdrawal_requests
                        (id, account_id, member_id, account_type, cash_bank_account_id, amount, business_date,
                         cv_ref, board_resolution_ref, reason, status, prepared_by_user_id, approved_by_user_id, journal_entry_id, created_at_utc, decided_at_utc)
                    VALUES
                        (@id, @accid, @mid, @atype, @cbid, @amt, @bdate,
                         @cv, @bref, @reason, 'PENDING_APPROVAL', @prep, NULL, NULL, @now, NULL);
                    """;
                cmd.Parameters.AddWithValue("id", reqId);
                cmd.Parameters.AddWithValue("accid", accountId);
                cmd.Parameters.AddWithValue("mid", memberId);
                cmd.Parameters.AddWithValue("atype", normalizedType);
                cmd.Parameters.AddWithValue("cbid", cashBankAccountId);
                cmd.Parameters.AddWithValue("amt", amt);
                cmd.Parameters.AddWithValue("bdate", businessDate);
                cmd.Parameters.AddWithValue("cv", (object?)cvRef?.Trim() ?? DBNull.Value);
                cmd.Parameters.AddWithValue("bref", (object?)boardResolutionRef?.Trim() ?? DBNull.Value);
                cmd.Parameters.AddWithValue("reason", reason.Trim());
                cmd.Parameters.AddWithValue("prep", actor.UserId);
                cmd.Parameters.AddWithValue("now", now);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "CapitalDeposits",
                "RequestWithdrawal",
                "WithdrawalRequest",
                reqId.ToString(),
                $"Requested {normalizedType} withdrawal of {amt:N2} for {member.MemberCode} (pending approval).",
                ReferenceNo: cvRef,
                BoardResolutionRef: boardResolutionRef?.Trim()), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);

            var approvalMatrix = await policyService.GetApprovalMatrixAsync(cancellationToken);
            if (!approvalMatrix.RequireMakerCheckerOnWithdrawals &&
                actor.IsInRole(CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin))
            {
                return await ApproveWithdrawalAsync(reqId, cancellationToken);
            }

            return new WithdrawalRequestDto(
                reqId, accountId, memberId, normalizedType, cashBankAccountId, amt, businessDate,
                cvRef?.Trim(), reason.Trim(), "PENDING_APPROVAL", actor.UserId, null, null, now, null, boardResolutionRef?.Trim());
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<WithdrawalRequestDto> ApproveWithdrawalAsync(Guid withdrawalRequestId, CancellationToken cancellationToken)
    {
        var approver = actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            WithdrawalRequestDto req;
            await using (var selCmd = unitOfWork.Connection.CreateCommand())
            {
                selCmd.Transaction = unitOfWork.CurrentTransaction;
                selCmd.CommandText = """
                    SELECT id, account_id, member_id, account_type, cash_bank_account_id, amount, business_date,
                           cv_ref, reason, status, prepared_by_user_id, approved_by_user_id, journal_entry_id,
                           created_at_utc, decided_at_utc, board_resolution_ref
                    FROM capital.withdrawal_requests
                    WHERE id = @id
                    FOR UPDATE;
                    """;
                selCmd.Parameters.AddWithValue("id", withdrawalRequestId);
                await using var reader = await selCmd.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                {
                    throw new NotFoundDomainException($"Withdrawal request '{withdrawalRequestId}' was not found.");
                }

                req = ReadWithdrawal(reader);
            }

            if (req.Status != "PENDING_APPROVAL")
            {
                throw new DomainRuleException("WITHDRAWAL_NOT_PENDING", $"Withdrawal request is already '{req.Status}'.");
            }

            var approvalMatrix = await policyService.GetApprovalMatrixAsync(cancellationToken);
            var smallBranchOverride = await tenancyService.IsSmallBranchOverrideEnabledAsync(cancellationToken);
            if (approvalMatrix.RequireMakerCheckerOnWithdrawals && req.PreparedByUserId == approver.UserId && !smallBranchOverride)
            {
                throw new ForbiddenOperationException("Maker-checker violation: withdrawal must be approved by a second distinct user.");
            }

            // Re-lock capital account FOR UPDATE to eliminate concurrent overdraft & RA 9520 TOCTOU races
            var member = await membershipService.GetMemberSummaryByIdAsync(req.MemberId, cancellationToken);
            var treasuryAcct = await treasuryService.GetAccountByIdAsync(req.CashBankAccountId, cancellationToken);
            var (accountId, currentBalance) = await EnsureAndLockAccountAsync(req.MemberId, req.AccountType, cancellationToken);

            await EnforceWithdrawalEligibilityRulesAsync(member, req.AccountType, currentBalance, req.Amount, req.BoardResolutionRef, cancellationToken);

            var eventId = req.Id.ToString();
            if (!string.IsNullOrWhiteSpace(req.CvRef))
            {
                await serialRegistry.RegisterPhysicalSerialInActiveTxAsync(
                    PhysicalSerialTypes.CashVoucher, req.CvRef, "CapitalDeposits", eventId, cancellationToken);
            }

            var glRole = req.AccountType == CapitalAccountTypes.Cbu
                ? SystemAccountRoles.MembersShareCapital
                : SystemAccountRoles.MembersSavingsDeposits;
            var desc = $"{req.AccountType} withdrawal for {member.MemberCode} ({member.FullName}): {req.Reason}";

            var jv = await accountingGl.PostOperationalEntryInActiveTxAsync(new PostJournalCommand(
                req.BusinessDate,
                desc,
                "CapitalDeposits",
                $"{req.AccountType}Withdrawal",
                eventId,
                [
                    new JournalLineInput(null, glRole, req.Amount, 0m, MemberId: req.MemberId, Memo: desc),
                    new JournalLineInput(treasuryAcct.GlAccountId, null, 0m, req.Amount, MemberId: req.MemberId, Memo: desc)
                ]), cancellationToken);

            await treasuryService.RecordMovementInActiveTxAsync(new RecordTreasuryMovementCommand(
                req.CashBankAccountId, req.BusinessDate, "DISBURSEMENT", req.Amount, member.FullName, "CapitalDeposits", eventId,
                MemberId: req.MemberId, OrCvRef: req.CvRef, JournalEntryId: jv.Id), cancellationToken);

            var nextBalance = currentBalance - req.Amount;
            await UpdateAccountBalanceAsync(accountId, nextBalance, cancellationToken);
            var entry = await InsertLedgerEntryAsync(
                accountId, req.MemberId, req.AccountType, req.BusinessDate, "WITHDRAWAL", req.Amount, nextBalance,
                req.CvRef, "CapitalDeposits", eventId, jv.Id, approver.UserId, cancellationToken);

            var now = clock.UtcNow;
            await using (var updReq = unitOfWork.Connection.CreateCommand())
            {
                updReq.Transaction = unitOfWork.CurrentTransaction;
                updReq.CommandText = """
                    UPDATE capital.withdrawal_requests
                    SET status = 'APPROVED', approved_by_user_id = @appr, journal_entry_id = @jeid, decided_at_utc = @now
                    WHERE id = @id;
                    """;
                updReq.Parameters.AddWithValue("appr", approver.UserId);
                updReq.Parameters.AddWithValue("jeid", jv.Id);
                updReq.Parameters.AddWithValue("now", now);
                updReq.Parameters.AddWithValue("id", req.Id);
                await updReq.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "CapitalDeposits",
                "ApproveWithdrawal",
                "WithdrawalRequest",
                req.Id.ToString(),
                $"Approved {req.AccountType} withdrawal of {req.Amount:N2} for {member.MemberCode} (New Bal: {nextBalance:N2}, JV {jv.VoucherNo}).",
                ReferenceNo: req.CvRef ?? entry.ReferenceNo,
                OverrideUsed: req.PreparedByUserId == approver.UserId && smallBranchOverride), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return req with { Status = "APPROVED", ApprovedByUserId = approver.UserId, JournalEntryId = jv.Id, DecidedAtUtc = now };
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<WithdrawalRequestDto> RejectWithdrawalAsync(Guid withdrawalRequestId, string reason, CancellationToken cancellationToken)
    {
        var approver = actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new DomainRuleException("REJECTION_REASON_REQUIRED", "A documented reason is required to reject a withdrawal request.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            WithdrawalRequestDto req;
            await using (var selCmd = unitOfWork.Connection.CreateCommand())
            {
                selCmd.Transaction = unitOfWork.CurrentTransaction;
                selCmd.CommandText = """
                    SELECT id, account_id, member_id, account_type, cash_bank_account_id, amount, business_date,
                           cv_ref, reason, status, prepared_by_user_id, approved_by_user_id, journal_entry_id,
                           created_at_utc, decided_at_utc, board_resolution_ref
                    FROM capital.withdrawal_requests
                    WHERE id = @id
                    FOR UPDATE;
                    """;
                selCmd.Parameters.AddWithValue("id", withdrawalRequestId);
                await using var reader = await selCmd.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                {
                    throw new NotFoundDomainException($"Withdrawal request '{withdrawalRequestId}' was not found.");
                }

                req = ReadWithdrawal(reader);
            }

            if (req.Status != "PENDING_APPROVAL")
            {
                throw new DomainRuleException("WITHDRAWAL_NOT_PENDING", $"Withdrawal request is already '{req.Status}'.");
            }

            var now = clock.UtcNow;
            await using (var updCmd = unitOfWork.Connection.CreateCommand())
            {
                updCmd.Transaction = unitOfWork.CurrentTransaction;
                updCmd.CommandText = """
                    UPDATE capital.withdrawal_requests
                    SET status = 'REJECTED', approved_by_user_id = @appr, decided_at_utc = @now
                    WHERE id = @id;
                    """;
                updCmd.Parameters.AddWithValue("appr", approver.UserId);
                updCmd.Parameters.AddWithValue("now", now);
                updCmd.Parameters.AddWithValue("id", req.Id);
                await updCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "CapitalDeposits",
                "RejectWithdrawal",
                "WithdrawalRequest",
                req.Id.ToString(),
                $"Rejected {req.AccountType} withdrawal request ({req.Amount:N2}) by {approver.Username}. Reason: {reason.Trim()}.",
                ReferenceNo: req.CvRef), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return req with { Status = "REJECTED", ApprovedByUserId = approver.UserId, DecidedAtUtc = now };
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<CapitalLedgerEntryDto> RecordAdjustmentAsync(
        Guid memberId,
        string accountType,
        DateOnly businessDate,
        string direction,
        decimal amount,
        Guid counterAccountId,
        string boardResolutionRef,
        string reason,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        var normalizedType = NormalizeAccountType(accountType);
        await tenancyService.RequireModuleEnabledAsync(normalizedType == CapitalAccountTypes.Cbu ? "CbuShareCapital" : "Savings", cancellationToken);
        var dir = (direction ?? string.Empty).Trim().ToUpperInvariant();
        if (dir is not ("CREDIT" or "DEBIT"))
        {
            throw new DomainRuleException("INVALID_ADJUSTMENT_DIRECTION", "Adjustment direction must be CREDIT or DEBIT.");
        }

        var amt = Money.Php(amount).Amount;
        if (amt <= 0m)
        {
            throw new DomainRuleException("INVALID_ADJUSTMENT_AMOUNT", "Adjustment amount must be positive.");
        }

        if (string.IsNullOrWhiteSpace(boardResolutionRef) || string.IsNullOrWhiteSpace(reason))
        {
            throw new DomainRuleException("ADJUSTMENT_AUTHORIZATION_REQUIRED", "Board Resolution Ref and reason are required for capital adjustments.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var member = await membershipService.GetMemberSummaryByIdAsync(memberId, cancellationToken);
            var counterAcct = await accountingGl.GetAccountByIdAsync(counterAccountId, cancellationToken);
            if (!counterAcct.IsActive)
            {
                throw new DomainRuleException("INACTIVE_GL_ACCOUNT", $"Counter GL account '{counterAcct.AccountCode}' is inactive.");
            }

            if (counterAcct.SystemRole is SystemAccountRoles.CashOnHand or SystemAccountRoles.PettyCash
                or SystemAccountRoles.BankGeneral or SystemAccountRoles.BankSavings
                or SystemAccountRoles.LoansReceivable or SystemAccountRoles.TradeAccountsReceivable
                or SystemAccountRoles.MembersShareCapital or SystemAccountRoles.MembersSavingsDeposits)
            {
                throw new DomainRuleException("CONTROL_ACCOUNT_PROTECTED", $"Cannot use protected control account '{counterAcct.AccountTitle}' as direct adjustment counter-account.");
            }

            if (await treasuryService.IsGlAccountBoundToTreasuryAsync(counterAcct.Id, cancellationToken))
            {
                throw new DomainRuleException("CONTROL_ACCOUNT_PROTECTED", $"Cannot use Treasury-bound Cash/Bank GL account '{counterAcct.AccountCode} — {counterAcct.AccountTitle}' as a direct capital adjustment counter-account.");
            }

            var (accountId, currentBalance) = await EnsureAndLockAccountAsync(memberId, normalizedType, cancellationToken);
            if (dir == "DEBIT" && currentBalance < amt)
            {
                throw new DomainRuleException("INSUFFICIENT_CAPITAL_BALANCE", $"Cannot debit {amt:N2}; current {normalizedType} balance is {currentBalance:N2}.");
            }

            var nextBalance = dir == "CREDIT" ? currentBalance + amt : currentBalance - amt;
            var glRole = normalizedType == CapitalAccountTypes.Cbu
                ? SystemAccountRoles.MembersShareCapital
                : SystemAccountRoles.MembersSavingsDeposits;
            var eventId = $"ADJ-{Guid.NewGuid()}";
            var desc = $"{normalizedType} {dir} adjustment for {member.MemberCode} (BR {boardResolutionRef.Trim()}): {reason.Trim()}";

            List<JournalLineInput> lines = dir == "CREDIT"
                ? [new(counterAcct.Id, null, amt, 0m, MemberId: memberId, Memo: desc), new(null, glRole, 0m, amt, MemberId: memberId, Memo: desc)]
                : [new(null, glRole, amt, 0m, MemberId: memberId, Memo: desc), new(counterAcct.Id, null, 0m, amt, MemberId: memberId, Memo: desc)];

            var jv = await accountingGl.PostOperationalEntryInActiveTxAsync(new PostJournalCommand(
                businessDate, desc, "CapitalDeposits", $"{normalizedType}Adjustment", eventId, lines, ForcePosted: true), cancellationToken);

            await UpdateAccountBalanceAsync(accountId, nextBalance, cancellationToken);
            var entry = await InsertLedgerEntryAsync(
                accountId, memberId, normalizedType, businessDate, "ADJUSTMENT", amt, nextBalance,
                boardResolutionRef.Trim(), "CapitalDeposits", eventId, jv.Id, actor.UserId, cancellationToken);

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "CapitalDeposits",
                "RecordCapitalAdjustment",
                "CapitalAccount",
                accountId.ToString(),
                $"Recorded {dir} adjustment of {amt:N2} on {member.MemberCode} {normalizedType} (New Bal: {nextBalance:N2}, JV {jv.VoucherNo}).",
                ReferenceNo: entry.ReferenceNo,
                BoardResolutionRef: boardResolutionRef.Trim()), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return entry;
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<CapitalLedgerEntryDto> DebitForDebtOffsetInActiveTxAsync(
        Guid memberId,
        string accountType,
        DateOnly businessDate,
        decimal amount,
        string sourceEventId,
        Guid journalEntryId,
        string referenceNo,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireAuthenticated();
        var normalizedType = NormalizeAccountType(accountType);
        var amt = Money.Php(amount).Amount;
        if (amt <= 0m)
        {
            throw new DomainRuleException("INVALID_OFFSET_AMOUNT", "Debt offset amount must be positive.");
        }

        var (accountId, currentBalance) = await EnsureAndLockAccountAsync(memberId, normalizedType, cancellationToken);
        if (currentBalance < amt)
        {
            throw new DomainRuleException("INSUFFICIENT_CAPITAL_BALANCE", $"Insufficient {normalizedType} balance ({currentBalance:N2}) for debt offset of {amt:N2}.");
        }

        var nextBalance = currentBalance - amt;
        await UpdateAccountBalanceAsync(accountId, nextBalance, cancellationToken);
        return await InsertLedgerEntryAsync(
            accountId, memberId, normalizedType, businessDate, "ADJUSTMENT", amt, nextBalance,
            referenceNo, "CapitalDeposits", sourceEventId, journalEntryId, actor.UserId, cancellationToken);
    }

    public async Task<CapitalReversalRequestDto> RequestDepositReversalAsync(
        Guid entryId,
        DateOnly businessDate,
        string reason,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 4)
        {
            throw new DomainRuleException("REVERSAL_REASON_REQUIRED", "A documented reversal reason (min 4 characters) is required.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var orig = await GetLedgerEntryByIdAsync(entryId, cancellationToken);
            await tenancyService.RequireModuleEnabledAsync(orig.AccountType == CapitalAccountTypes.Cbu ? "CbuShareCapital" : "Savings", cancellationToken);
            if (orig.EntryType != "DEPOSIT")
            {
                throw new DomainRuleException("ONLY_DEPOSIT_REVERSIBLE", $"Ledger entry '{orig.ReferenceNo}' is type '{orig.EntryType}'; only DEPOSIT entries can be reversed via this workflow.");
            }

            var reqId = Guid.NewGuid();
            var now = clock.UtcNow;
            try
            {
                await using var insCmd = unitOfWork.Connection.CreateCommand();
                insCmd.Transaction = unitOfWork.CurrentTransaction;
                insCmd.CommandText = """
                    INSERT INTO capital.entry_reversal_requests
                        (id, entry_id, member_id, account_type, business_date, reason, status, prepared_by_user_id, created_at_utc)
                    VALUES
                        (@id, @eid, @mid, @atype, @bdate, @reason, 'PENDING_APPROVAL', @prep, @now);
                    """;
                insCmd.Parameters.AddWithValue("id", reqId);
                insCmd.Parameters.AddWithValue("eid", orig.Id);
                insCmd.Parameters.AddWithValue("mid", orig.MemberId);
                insCmd.Parameters.AddWithValue("atype", orig.AccountType);
                insCmd.Parameters.AddWithValue("bdate", businessDate);
                insCmd.Parameters.AddWithValue("reason", reason.Trim());
                insCmd.Parameters.AddWithValue("prep", actor.UserId);
                insCmd.Parameters.AddWithValue("now", now);
                await insCmd.ExecuteNonQueryAsync(cancellationToken);
            }
            catch (PostgresException ex) when (ex.SqlState == "23505")
            {
                throw new ConflictOperationException("REVERSAL_ALREADY_REQUESTED", $"Capital deposit '{orig.ReferenceNo}' already has a pending or approved reversal.");
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "CapitalDeposits",
                "RequestDepositReversal",
                "CapitalReversalRequest",
                reqId.ToString(),
                $"Requested reversal for {orig.AccountType} deposit {orig.ReferenceNo} ({orig.Amount:N2}): {reason.Trim()}.",
                ReferenceNo: orig.OrCvRef ?? orig.ReferenceNo), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return new CapitalReversalRequestDto(reqId, orig.Id, orig.MemberId, orig.AccountType, businessDate, reason.Trim(), "PENDING_APPROVAL", actor.UserId, null, null, now, null);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<CapitalReversalRequestDto> ApproveDepositReversalAsync(Guid entryId, CancellationToken cancellationToken)
    {
        var approver = actorContext.RequireRole(CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            CapitalReversalRequestDto revReq;
            await using (var selCmd = unitOfWork.Connection.CreateCommand())
            {
                selCmd.Transaction = unitOfWork.CurrentTransaction;
                selCmd.CommandText = """
                    SELECT id, entry_id, member_id, account_type, business_date, reason, status,
                           prepared_by_user_id, approved_by_user_id, reversal_journal_entry_id, created_at_utc, decided_at_utc
                    FROM capital.entry_reversal_requests
                    WHERE entry_id = @eid AND status = 'PENDING_APPROVAL'
                    FOR UPDATE;
                    """;
                selCmd.Parameters.AddWithValue("eid", entryId);
                await using var r = await selCmd.ExecuteReaderAsync(cancellationToken);
                if (!await r.ReadAsync(cancellationToken))
                {
                    throw new NotFoundDomainException($"No pending reversal request found for capital entry '{entryId}'.");
                }

                revReq = ReadCapitalReversal(r);
            }

            var smallBranchOverride = await tenancyService.IsSmallBranchOverrideEnabledAsync(cancellationToken) &&
                                      approver.IsInRole(CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
            if (revReq.PreparedByUserId == approver.UserId && !smallBranchOverride)
            {
                throw new ForbiddenOperationException("Maker-checker violation: reversing a capital deposit requires a second distinct approver (Bookkeeper / Branch Head).");
            }

            var orig = await GetLedgerEntryByIdAsync(entryId, cancellationToken);
            await tenancyService.RequireModuleEnabledAsync(orig.AccountType == CapitalAccountTypes.Cbu ? "CbuShareCapital" : "Savings", cancellationToken);
            var member = await membershipService.GetMemberSummaryByIdAsync(orig.MemberId, cancellationToken);

            // Canonical lock order: Capital -> Treasury -> GL
            var (accountId, currentBalance) = await EnsureAndLockAccountAsync(orig.MemberId, orig.AccountType, cancellationToken);
            if (currentBalance < orig.Amount)
            {
                throw new DomainRuleException(
                    "INSUFFICIENT_CAPITAL_BALANCE",
                    $"Cannot reverse deposit {orig.ReferenceNo} ({orig.Amount:N2}); member {orig.AccountType} balance is only {currentBalance:N2}.");
            }

            if (!orig.JournalEntryId.HasValue)
            {
                throw new DomainRuleException("MISSING_JOURNAL_ENTRY", $"Original deposit '{orig.ReferenceNo}' is not linked to a posted journal entry.");
            }

            var origTreasury = await treasuryService.FindTransactionBySourceEventIdAsync(orig.SourceEventId, cancellationToken)
                ?? throw new NotFoundDomainException($"Original Treasury receipt for deposit '{orig.ReferenceNo}' was not found.");

            var revJv = await accountingGl.ReverseJournalEntryInActiveTxAsync(
                orig.JournalEntryId.Value, revReq.BusinessDate, revReq.Reason, cancellationToken);

            await treasuryService.RecordMovementInActiveTxAsync(new RecordTreasuryMovementCommand(
                origTreasury.CashBankAccountId, revReq.BusinessDate, "DISBURSEMENT", orig.Amount,
                $"[REVERSAL] {member.FullName}", "CapitalDeposits", $"REV-CAP-{orig.Id}",
                MemberId: orig.MemberId, OrCvRef: orig.OrCvRef ?? orig.ReferenceNo, JournalEntryId: revJv.Id), cancellationToken);

            var nextBalance = currentBalance - orig.Amount;
            await UpdateAccountBalanceAsync(accountId, nextBalance, cancellationToken);
            var revEntry = await InsertLedgerEntryAsync(
                accountId, orig.MemberId, orig.AccountType, revReq.BusinessDate, "ADJUSTMENT", orig.Amount, nextBalance,
                orig.OrCvRef ?? orig.ReferenceNo, "CapitalDeposits", $"REV-CAP-{orig.Id}", revJv.Id, approver.UserId, cancellationToken);

            // Permanently burn linked BIR OR serial as VOIDED
            await serialRegistry.VoidSerialBySourceInActiveTxAsync("CapitalDeposits", orig.SourceEventId, revReq.Reason, cancellationToken);

            var now = clock.UtcNow;
            await using (var updRev = unitOfWork.Connection.CreateCommand())
            {
                updRev.Transaction = unitOfWork.CurrentTransaction;
                updRev.CommandText = """
                    UPDATE capital.entry_reversal_requests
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
                "CapitalDeposits",
                "ApproveDepositReversal",
                "CapitalReversalRequest",
                revReq.Id.ToString(),
                $"Reversed {orig.AccountType} deposit {orig.ReferenceNo} ({orig.Amount:N2}, new bal {nextBalance:N2}, rev entry {revEntry.ReferenceNo}, GL {revJv.VoucherNo}); BIR serial voided.",
                ReferenceNo: orig.OrCvRef ?? orig.ReferenceNo,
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

    public async Task<IReadOnlyList<CapitalReversalRequestDto>> ListDepositReversalsAsync(string? status, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, entry_id, member_id, account_type, business_date, reason, status,
                   prepared_by_user_id, approved_by_user_id, reversal_journal_entry_id, created_at_utc, decided_at_utc
            FROM capital.entry_reversal_requests
            WHERE (@st IS NULL OR status = @st)
            ORDER BY created_at_utc DESC
            LIMIT 200;
            """;
        var st = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();
        cmd.Parameters.Add(new NpgsqlParameter("st", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)st ?? DBNull.Value });

        var list = new List<CapitalReversalRequestDto>();
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await r.ReadAsync(cancellationToken))
        {
            list.Add(ReadCapitalReversal(r));
        }

        return list;
    }

    public async Task<IReadOnlyList<MemberCapitalBalanceRowDto>> ListAllMemberBalancesAsync(CancellationToken cancellationToken)
    {
        actorContext.RequireRole(
            CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead,
            CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);
        await unitOfWork.OpenAsync(cancellationToken);

        var balances = new Dictionary<Guid, (decimal Cbu, decimal Savings)>();
        await using (var cmd = unitOfWork.Connection.CreateCommand())
        {
            cmd.Transaction = unitOfWork.CurrentTransaction;
            cmd.CommandText = """
                SELECT member_id,
                       COALESCE(SUM(current_balance) FILTER (WHERE account_type = 'CBU'), 0),
                       COALESCE(SUM(current_balance) FILTER (WHERE account_type = 'SAVINGS'), 0)
                FROM capital.capital_accounts
                GROUP BY member_id;
                """;
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                balances[r.GetGuid(0)] = (r.GetDecimal(1), r.GetDecimal(2));
            }
        }

        var members = await membershipService.ListMembersAsync(null, null, 2000, cancellationToken);
        var rows = new List<MemberCapitalBalanceRowDto>(members.Count);
        foreach (var m in members)
        {
            var (cbu, sav) = balances.TryGetValue(m.Id, out var b) ? b : (0m, 0m);
            rows.Add(new MemberCapitalBalanceRowDto(m.Id, m.MemberCode, m.FullName, m.MembershipStatus, cbu, sav, cbu + sav));
        }

        return rows;
    }

    private async Task EnforceWithdrawalEligibilityRulesAsync(
        MemberSummaryDto member,
        string accountType,
        decimal currentBalance,
        decimal amount,
        string? boardResolutionRef,
        CancellationToken cancellationToken)
    {
        if (currentBalance < amount)
        {
            throw new DomainRuleException(
                "INSUFFICIENT_CAPITAL_BALANCE",
                $"Overdraft blocked: {member.MemberCode} {accountType} balance is {currentBalance:N2}, cannot withdraw {amount:N2}.");
        }

        if (accountType == CapitalAccountTypes.Cbu)
        {
            // RA 9520 Share Capital protection and mandatory debt offset before cash release
            var isTerminated = member.MembershipStatus is MembershipStatuses.Withdrawn or MembershipStatuses.Deceased;
            if (!isTerminated)
            {
                var migsPolicy = await policyService.GetMigsPolicyAsync(cancellationToken);
                if (currentBalance - amount < migsPolicy.MinimumPaidUpCbu)
                {
                    throw new DomainRuleException(
                        "RA9520_CBU_MIN_SHARE_PROTECTED",
                        $"RA 9520 Share Capital protection: Active member '{member.MemberCode}' must retain at least {migsPolicy.MinimumPaidUpCbu:N2} paid-up CBU (remaining would be {currentBalance - amount:N2}). Full CBU withdrawal requires membership termination (WITHDRAWN/DECEASED).");
                }

                if (string.IsNullOrWhiteSpace(boardResolutionRef))
                {
                    throw new DomainRuleException(
                        "BOARD_RESOLUTION_REQUIRED",
                        "Withdrawing excess Share Capital (CBU) above minimum share requirement requires a Board Resolution Reference.");
                }
            }

            var unpaidLoans = await loanObligationLookup.GetMemberActiveLoanPrincipalAsync(member.Id, cancellationToken);
            var openTradeAr = await tradeArLookup.GetMemberOpenTradeArAsync(member.Id, cancellationToken);
            if (unpaidLoans > 0m || openTradeAr > 0m)
            {
                throw new DomainRuleException(
                    "MEMBER_OUTSTANDING_DEBT_OFFSET_REQUIRED",
                    $"RA 9520 Debt Offset required: Member '{member.MemberCode}' has unpaid cooperative obligations (Loans Receivable: {unpaidLoans:N2}, Open Trade AR: {openTradeAr:N2}). Settle or apply CBU Debt Offset first before cash release.");
            }
        }
        else if (accountType == CapitalAccountTypes.Savings)
        {
            // Configurable Savings Retention hold enforcement while active loans remain unpaid
            var heldSavings = await loanObligationLookup.GetMemberHeldSavingsRetentionAmountAsync(member.Id, cancellationToken);
            if (heldSavings > 0m && currentBalance - amount < heldSavings)
            {
                throw new DomainRuleException(
                    "SAVINGS_RETENTION_HELD",
                    $"Savings withdrawal blocked: {heldSavings:N2} is held as mandatory loan savings retention until active loan(s) are paid off (available to withdraw: {Math.Max(0m, currentBalance - heldSavings):N2}).");
            }
        }
    }

    private async Task<CapitalLedgerEntryDto> GetLedgerEntryByIdAsync(Guid entryId, CancellationToken cancellationToken)
    {
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, reference_no, account_id, member_id, account_type, business_date, entry_type,
                   amount, running_balance, or_cv_ref, source_module, source_event_id, journal_entry_id, recorded_at_utc
            FROM capital.capital_ledger_entries
            WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("id", entryId);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new NotFoundDomainException($"Capital ledger entry '{entryId}' was not found.");
        }

        return new CapitalLedgerEntryDto(
            reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetGuid(3),
            reader.GetString(4), reader.GetFieldValue<DateOnly>(5), reader.GetString(6),
            reader.GetDecimal(7), reader.GetDecimal(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.GetString(10), reader.GetString(11),
            reader.IsDBNull(12) ? null : reader.GetGuid(12),
            reader.GetFieldValue<DateTimeOffset>(13));
    }

    private static CapitalReversalRequestDto ReadCapitalReversal(NpgsqlDataReader r) =>
        new(
            r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetString(3),
            r.GetFieldValue<DateOnly>(4), r.GetString(5), r.GetString(6), r.GetGuid(7),
            r.IsDBNull(8) ? null : r.GetGuid(8),
            r.IsDBNull(9) ? null : r.GetGuid(9),
            r.GetFieldValue<DateTimeOffset>(10),
            r.IsDBNull(11) ? null : r.GetFieldValue<DateTimeOffset>(11));

    public async Task<CapitalLedgerEntryDto> CreditLoanRetentionInActiveTxAsync(
        Guid memberId,
        string accountType,
        DateOnly businessDate,
        decimal amount,
        string sourceEventId,
        Guid journalEntryId,
        string? orRef,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireAuthenticated();
        var normalizedType = NormalizeAccountType(accountType);
        var amt = Money.Php(amount).Amount;
        if (amt <= 0m)
        {
            throw new DomainRuleException("INVALID_RETENTION_AMOUNT", "Loan retention credit amount must be positive.");
        }

        var (accountId, currentBalance) = await EnsureAndLockAccountAsync(memberId, normalizedType, cancellationToken);
        var nextBalance = currentBalance + amt;
        await UpdateAccountBalanceAsync(accountId, nextBalance, cancellationToken);

        return await InsertLedgerEntryAsync(
            accountId, memberId, normalizedType, businessDate, "LOAN_RETENTION_CREDIT", amt, nextBalance,
            orRef, "Lending", sourceEventId, journalEntryId, actor.UserId, cancellationToken);
    }

    public async Task<CapitalLedgerEntryDto> PostOpeningBalanceInActiveTxAsync(
        Guid memberId,
        string accountType,
        DateOnly businessDate,
        decimal amount,
        string sourceEventId,
        Guid journalEntryId,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireAuthenticated();
        var normalizedType = NormalizeAccountType(accountType);
        var amt = Money.Php(amount).Amount;
        if (amt <= 0m)
        {
            throw new DomainRuleException("INVALID_OPENING_AMOUNT", "Opening balance amount must be positive.");
        }

        var (accountId, currentBalance) = await EnsureAndLockAccountAsync(memberId, normalizedType, cancellationToken);
        var nextBalance = currentBalance + amt;
        await UpdateAccountBalanceAsync(accountId, nextBalance, cancellationToken);

        return await InsertLedgerEntryAsync(
            accountId, memberId, normalizedType, businessDate, "OPENING_BALANCE", amt, nextBalance,
            "MIGRATION", "Migration", sourceEventId, journalEntryId, actor.UserId, cancellationToken);
    }

    public async Task<IReadOnlyList<CapitalAccountDto>> GetMemberAccountsAsync(Guid memberId, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, member_id, account_type, current_balance, updated_at_utc
            FROM capital.capital_accounts
            WHERE member_id = @mid
            ORDER BY account_type ASC;
            """;
        cmd.Parameters.AddWithValue("mid", memberId);

        var list = new List<CapitalAccountDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new CapitalAccountDto(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2),
                reader.GetDecimal(3), reader.GetFieldValue<DateTimeOffset>(4)));
        }

        return list;
    }

    public async Task<IReadOnlyList<CapitalLedgerEntryDto>> GetMemberLedgerAsync(Guid memberId, int limit, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, reference_no, account_id, member_id, account_type, business_date, entry_type,
                   amount, running_balance, or_cv_ref, source_module, source_event_id, journal_entry_id, recorded_at_utc
            FROM capital.capital_ledger_entries
            WHERE member_id = @mid
            ORDER BY recorded_at_utc DESC
            LIMIT @lim;
            """;
        cmd.Parameters.AddWithValue("mid", memberId);
        cmd.Parameters.AddWithValue("lim", Math.Clamp(limit, 1, 200));

        var list = new List<CapitalLedgerEntryDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new CapitalLedgerEntryDto(
                reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetGuid(3),
                reader.GetString(4), reader.GetFieldValue<DateOnly>(5), reader.GetString(6),
                reader.GetDecimal(7), reader.GetDecimal(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.GetString(10), reader.GetString(11),
                reader.IsDBNull(12) ? null : reader.GetGuid(12),
                reader.GetFieldValue<DateTimeOffset>(13)));
        }

        return list;
    }

    public async Task<IReadOnlyList<WithdrawalRequestDto>> ListWithdrawalRequestsAsync(string? status, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, account_id, member_id, account_type, cash_bank_account_id, amount, business_date,
                   cv_ref, reason, status, prepared_by_user_id, approved_by_user_id, journal_entry_id,
                   created_at_utc, decided_at_utc, board_resolution_ref
            FROM capital.withdrawal_requests
            WHERE (@status IS NULL OR status = @status)
            ORDER BY created_at_utc DESC
            LIMIT 100;
            """;
        var st = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();
        cmd.Parameters.Add(new NpgsqlParameter("status", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)st ?? DBNull.Value });

        var list = new List<WithdrawalRequestDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(ReadWithdrawal(reader));
        }

        return list;
    }

    public async Task<decimal> GetMemberBalanceAsync(Guid memberId, string accountType, CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = "SELECT COALESCE(current_balance, 0) FROM capital.capital_accounts WHERE member_id = @mid AND account_type = @atype;";
        cmd.Parameters.AddWithValue("mid", memberId);
        cmd.Parameters.AddWithValue("atype", NormalizeAccountType(accountType));
        var scalar = await cmd.ExecuteScalarAsync(cancellationToken);
        return scalar is null || scalar is DBNull ? 0m : Convert.ToDecimal(scalar);
    }

    public async Task<IReadOnlyList<SubledgerParityCheckDto>> ComputeChecksAsync(
        Func<string, Task<decimal>> getGlBalanceByRoleAsync,
        CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        decimal cbuSub = 0m, savSub = 0m;
        await using (var cmd = unitOfWork.Connection.CreateCommand())
        {
            cmd.Transaction = unitOfWork.CurrentTransaction;
            cmd.CommandText = """
                SELECT account_type, COALESCE(SUM(current_balance), 0)
                FROM capital.capital_accounts
                GROUP BY account_type;
                """;
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                if (reader.GetString(0) == CapitalAccountTypes.Cbu) cbuSub = reader.GetDecimal(1);
                if (reader.GetString(0) == CapitalAccountTypes.Savings) savSub = reader.GetDecimal(1);
            }
        }

        var cbuGl = await getGlBalanceByRoleAsync(SystemAccountRoles.MembersShareCapital);
        var savGl = await getGlBalanceByRoleAsync(SystemAccountRoles.MembersSavingsDeposits);

        return
        [
            new SubledgerParityCheckDto("Capital: Members' Share Capital (CBU)", SystemAccountRoles.MembersShareCapital, cbuSub, cbuGl, cbuSub - cbuGl, cbuSub == cbuGl),
            new SubledgerParityCheckDto("Deposits: Members' Savings Deposits", SystemAccountRoles.MembersSavingsDeposits, savSub, savGl, savSub - savGl, savSub == savGl)
        ];
    }

    private async Task<(Guid AccountId, decimal CurrentBalance)> EnsureAndLockAccountAsync(
        Guid memberId,
        string accountType,
        CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        await using (var insCmd = unitOfWork.Connection.CreateCommand())
        {
            insCmd.Transaction = unitOfWork.CurrentTransaction;
            insCmd.CommandText = """
                INSERT INTO capital.capital_accounts (id, member_id, account_type, current_balance, created_at_utc, updated_at_utc)
                VALUES (@id, @mid, @atype, 0, @now, @now)
                ON CONFLICT (member_id, account_type) DO NOTHING;
                """;
            insCmd.Parameters.AddWithValue("id", Guid.NewGuid());
            insCmd.Parameters.AddWithValue("mid", memberId);
            insCmd.Parameters.AddWithValue("atype", accountType);
            insCmd.Parameters.AddWithValue("now", now);
            await insCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var lockCmd = unitOfWork.Connection.CreateCommand();
        lockCmd.Transaction = unitOfWork.CurrentTransaction;
        lockCmd.CommandText = """
            SELECT id, current_balance
            FROM capital.capital_accounts
            WHERE member_id = @mid AND account_type = @atype
            FOR UPDATE;
            """;
        lockCmd.Parameters.AddWithValue("mid", memberId);
        lockCmd.Parameters.AddWithValue("atype", accountType);

        await using var reader = await lockCmd.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return (reader.GetGuid(0), reader.GetDecimal(1));
    }

    private async Task UpdateAccountBalanceAsync(Guid accountId, decimal nextBalance, CancellationToken cancellationToken)
    {
        await using var updCmd = unitOfWork.Connection.CreateCommand();
        updCmd.Transaction = unitOfWork.CurrentTransaction;
        updCmd.CommandText = "UPDATE capital.capital_accounts SET current_balance = @bal, updated_at_utc = @now WHERE id = @id;";
        updCmd.Parameters.AddWithValue("bal", nextBalance);
        updCmd.Parameters.AddWithValue("now", clock.UtcNow);
        updCmd.Parameters.AddWithValue("id", accountId);
        await updCmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<CapitalLedgerEntryDto> InsertLedgerEntryAsync(
        Guid accountId,
        Guid memberId,
        string accountType,
        DateOnly businessDate,
        string entryType,
        decimal amount,
        decimal runningBalance,
        string? orCvRef,
        string sourceModule,
        string sourceEventId,
        Guid? journalEntryId,
        Guid actorUserId,
        CancellationToken cancellationToken)
    {
        await using var seqCmd = unitOfWork.Connection.CreateCommand();
        seqCmd.Transaction = unitOfWork.CurrentTransaction;
        seqCmd.CommandText = "SELECT nextval('capital.capital_tx_seq');";
        var seq = Convert.ToInt64(await seqCmd.ExecuteScalarAsync(cancellationToken));
        var refNo = $"CAP-{businessDate:yyyy}-{seq:D6}";
        var id = Guid.NewGuid();
        var now = clock.UtcNow;

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            INSERT INTO capital.capital_ledger_entries
                (id, reference_no, account_id, member_id, account_type, business_date, entry_type,
                 amount, running_balance, or_cv_ref, source_module, source_event_id, journal_entry_id,
                 recorded_by_user_id, recorded_at_utc)
            VALUES
                (@id, @refno, @accid, @mid, @atype, @bdate, @etype,
                 @amt, @rbal, @orcv, @smod, @seid, @jeid, @uid, @now);
            """;
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("refno", refNo);
        cmd.Parameters.AddWithValue("accid", accountId);
        cmd.Parameters.AddWithValue("mid", memberId);
        cmd.Parameters.AddWithValue("atype", accountType);
        cmd.Parameters.AddWithValue("bdate", businessDate);
        cmd.Parameters.AddWithValue("etype", entryType);
        cmd.Parameters.AddWithValue("amt", amount);
        cmd.Parameters.AddWithValue("rbal", runningBalance);
        cmd.Parameters.AddWithValue("orcv", (object?)orCvRef?.Trim() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("smod", sourceModule);
        cmd.Parameters.AddWithValue("seid", sourceEventId);
        cmd.Parameters.AddWithValue("jeid", (object?)journalEntryId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("uid", actorUserId);
        cmd.Parameters.AddWithValue("now", now);
        await cmd.ExecuteNonQueryAsync(cancellationToken);

        return new CapitalLedgerEntryDto(
            id, refNo, accountId, memberId, accountType, businessDate, entryType,
            amount, runningBalance, orCvRef?.Trim(), sourceModule, sourceEventId, journalEntryId, now);
    }

    public async Task<CapitalDashboardStatsDto> GetDashboardStatsAsync(CancellationToken cancellationToken)
    {
        actorContext.RequireRole(
            CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead,
            CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);
        await unitOfWork.OpenAsync(cancellationToken);

        decimal totalCbu, totalSavings;
        await using (var cmd = unitOfWork.Connection.CreateCommand())
        {
            cmd.Transaction = unitOfWork.CurrentTransaction;
            cmd.CommandText = """
                SELECT COALESCE(SUM(current_balance) FILTER (WHERE account_type = 'CBU'), 0),
                       COALESCE(SUM(current_balance) FILTER (WHERE account_type = 'SAVINGS'), 0)
                FROM capital.capital_accounts;
                """;
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
            await r.ReadAsync(cancellationToken);
            totalCbu = r.GetDecimal(0);
            totalSavings = r.GetDecimal(1);
        }

        int pendingWithdrawals;
        await using (var wCmd = unitOfWork.Connection.CreateCommand())
        {
            wCmd.Transaction = unitOfWork.CurrentTransaction;
            wCmd.CommandText = "SELECT COUNT(*) FROM capital.withdrawal_requests WHERE status = 'PENDING_APPROVAL';";
            pendingWithdrawals = Convert.ToInt32(await wCmd.ExecuteScalarAsync(cancellationToken));
        }

        return new CapitalDashboardStatsDto(totalCbu, totalSavings, pendingWithdrawals);
    }

    private static string NormalizeAccountType(string accountType)
    {
        var normalized = (accountType ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized is not (CapitalAccountTypes.Cbu or CapitalAccountTypes.Savings))
        {
            throw new DomainRuleException("INVALID_CAPITAL_ACCOUNT_TYPE", $"Unsupported capital account type '{accountType}'. Use CBU or SAVINGS.");
        }

        return normalized;
    }

    private static WithdrawalRequestDto ReadWithdrawal(NpgsqlDataReader reader) =>
        new(
            reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3),
            reader.GetGuid(4), reader.GetDecimal(5), reader.GetFieldValue<DateOnly>(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.GetString(8), reader.GetString(9), reader.GetGuid(10),
            reader.IsDBNull(11) ? null : reader.GetGuid(11),
            reader.IsDBNull(12) ? null : reader.GetGuid(12),
            reader.GetFieldValue<DateTimeOffset>(13),
            reader.IsDBNull(14) ? null : reader.GetFieldValue<DateTimeOffset>(14),
            reader.FieldCount > 15 && !reader.IsDBNull(15) ? reader.GetString(15) : null);
}
