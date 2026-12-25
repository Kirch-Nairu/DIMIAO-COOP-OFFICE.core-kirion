using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.AuditPrivacy.Contracts;
using DiCoPro.Modules.CapitalDeposits.Contracts;
using DiCoPro.Modules.Documents.Contracts;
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
        CancellationToken cancellationToken)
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

            if (currentBalance < amt)
            {
                throw new DomainRuleException(
                    "INSUFFICIENT_CAPITAL_BALANCE",
                    $"Overdraft blocked: {member.MemberCode} {normalizedType} balance is {currentBalance:N2}, cannot withdraw {amt:N2}.");
            }

            var reqId = Guid.NewGuid();
            var now = clock.UtcNow;

            await using (var cmd = unitOfWork.Connection.CreateCommand())
            {
                cmd.Transaction = unitOfWork.CurrentTransaction;
                cmd.CommandText = """
                    INSERT INTO capital.withdrawal_requests
                        (id, account_id, member_id, account_type, cash_bank_account_id, amount, business_date,
                         cv_ref, reason, status, prepared_by_user_id, approved_by_user_id, journal_entry_id, created_at_utc, decided_at_utc)
                    VALUES
                        (@id, @accid, @mid, @atype, @cbid, @amt, @bdate,
                         @cv, @reason, 'PENDING_APPROVAL', @prep, NULL, NULL, @now, NULL);
                    """;
                cmd.Parameters.AddWithValue("id", reqId);
                cmd.Parameters.AddWithValue("accid", accountId);
                cmd.Parameters.AddWithValue("mid", memberId);
                cmd.Parameters.AddWithValue("atype", normalizedType);
                cmd.Parameters.AddWithValue("cbid", cashBankAccountId);
                cmd.Parameters.AddWithValue("amt", amt);
                cmd.Parameters.AddWithValue("bdate", businessDate);
                cmd.Parameters.AddWithValue("cv", (object?)cvRef?.Trim() ?? DBNull.Value);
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
                ReferenceNo: cvRef), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);

            var approvalMatrix = await policyService.GetApprovalMatrixAsync(cancellationToken);
            if (!approvalMatrix.RequireMakerCheckerOnWithdrawals &&
                actor.IsInRole(CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin))
            {
                return await ApproveWithdrawalAsync(reqId, cancellationToken);
            }

            return new WithdrawalRequestDto(
                reqId, accountId, memberId, normalizedType, cashBankAccountId, amt, businessDate,
                cvRef?.Trim(), reason.Trim(), "PENDING_APPROVAL", actor.UserId, null, null, now, null);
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
                           created_at_utc, decided_at_utc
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

            // Re-lock capital account FOR UPDATE to eliminate concurrent overdraft races
            var member = await membershipService.GetMemberSummaryByIdAsync(req.MemberId, cancellationToken);
            var treasuryAcct = await treasuryService.GetAccountByIdAsync(req.CashBankAccountId, cancellationToken);
            var (accountId, currentBalance) = await EnsureAndLockAccountAsync(req.MemberId, req.AccountType, cancellationToken);

            if (currentBalance < req.Amount)
            {
                throw new DomainRuleException(
                    "INSUFFICIENT_CAPITAL_BALANCE",
                    $"Overdraft blocked on approval: {member.MemberCode} {req.AccountType} balance is {currentBalance:N2}, cannot withdraw {req.Amount:N2}.");
            }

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
                   created_at_utc, decided_at_utc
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
            reader.IsDBNull(14) ? null : reader.GetFieldValue<DateTimeOffset>(14));
}
