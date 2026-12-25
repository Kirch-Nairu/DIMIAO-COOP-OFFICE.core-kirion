using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.AuditPrivacy.Contracts;
using DiCoPro.Modules.Documents.Contracts;
using DiCoPro.Modules.PlatformTenancy.Contracts;
using DiCoPro.Modules.PolicyRules.Contracts;
using DiCoPro.Modules.Treasury.Contracts;
using Npgsql;

namespace DiCoPro.Modules.Treasury.Infrastructure;

public sealed class TreasuryService(
    IUnitOfWork unitOfWork,
    IBusinessClock clock,
    IActorContext actorContext,
    IPlatformTenancyService tenancyService,
    IPolicyRulesService policyService,
    IAccountingGlService accountingGl,
    IPhysicalSerialRegistryService serialRegistry,
    IAuditPrivacyService auditService) : ITreasuryService, ISubledgerParityProvider
{
    private static readonly HashSet<string> ProtectedControlAccountRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        SystemAccountRoles.CashOnHand,
        SystemAccountRoles.PettyCash,
        SystemAccountRoles.BankGeneral,
        SystemAccountRoles.BankSavings,
        SystemAccountRoles.LoansReceivable,
        SystemAccountRoles.MembersShareCapital,
        SystemAccountRoles.MembersSavingsDeposits,
        SystemAccountRoles.TradeAccountsReceivable
    };
    public async Task<IReadOnlyList<CashBankAccountDto>> SeedDefaultCashBankAccountsAsync(CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        var ownsTx = !unitOfWork.HasActiveTransaction;
        if (ownsTx) await unitOfWork.BeginTransactionAsync(cancellationToken);

        try
        {
            (string Code, string Name, string Kind, string? Bank, string GlRole)[] defaults =
            [
                ("CASH_ON_HAND", "Cash on Hand", "CASH", null, SystemAccountRoles.CashOnHand),
                ("PETTY_CASH", "Petty Cash Fund", "CASH", null, SystemAccountRoles.PettyCash),
                ("BANK_GENERAL", "Bank - General", "BANK", "Cooperative Depository Bank", SystemAccountRoles.BankGeneral),
                ("BANK_SAVINGS", "Bank - Savings", "BANK", "Cooperative Savings Bank", SystemAccountRoles.BankSavings)
            ];

            foreach (var def in defaults)
            {
                var glAcct = await accountingGl.ResolveAccountByRoleAsync(def.GlRole, cancellationToken);
                await using var cmd = unitOfWork.Connection.CreateCommand();
                cmd.Transaction = unitOfWork.CurrentTransaction;
                cmd.CommandText = """
                    INSERT INTO treasury.cash_bank_accounts
                        (id, account_code, account_name, account_kind, bank_name, masked_account_number,
                         gl_account_id, gl_system_role, opening_balance, current_balance, is_active)
                    VALUES
                        (@id, @code, @name, @kind, @bank, NULL, @glid, @glrole, 0, 0, TRUE)
                    ON CONFLICT (account_code) DO NOTHING;
                    """;
                cmd.Parameters.AddWithValue("id", Guid.NewGuid());
                cmd.Parameters.AddWithValue("code", def.Code);
                cmd.Parameters.AddWithValue("name", def.Name);
                cmd.Parameters.AddWithValue("kind", def.Kind);
                cmd.Parameters.AddWithValue("bank", (object?)def.Bank ?? DBNull.Value);
                cmd.Parameters.AddWithValue("glid", glAcct.Id);
                cmd.Parameters.AddWithValue("glrole", def.GlRole);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            if (ownsTx) await unitOfWork.CommitAsync(cancellationToken);
            return await ListCashBankAccountsAsync(cancellationToken);
        }
        catch
        {
            if (ownsTx) await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<IReadOnlyList<CashBankAccountDto>> ListCashBankAccountsAsync(CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, account_code, account_name, account_kind, bank_name, masked_account_number,
                   gl_account_id, gl_system_role, opening_balance, current_balance, is_active
            FROM treasury.cash_bank_accounts
            ORDER BY account_code ASC;
            """;

        var list = new List<CashBankAccountDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(ReadAccount(reader));
        }

        return list;
    }

    public async Task<IReadOnlyList<CashTransactionListItemDto>> ListRecentTransactionsAsync(int limit, CancellationToken cancellationToken)
    {
        actorContext.RequireRole(
            CooperativeRoles.Cashier,
            CooperativeRoles.Bookkeeper,
            CooperativeRoles.BranchHead,
            CooperativeRoles.AuditOversight,
            CooperativeRoles.SystemAdmin);
        await unitOfWork.OpenAsync(cancellationToken);

        var safeLimit = Math.Clamp(limit, 1, 200);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT t.id, t.reference_no, t.business_date, t.direction, t.cash_bank_account_id,
                   a.account_code, a.account_name, t.amount, t.counterparty_name, t.member_id,
                   t.source_module, t.or_cv_ref, t.recorded_at_utc
            FROM treasury.cash_transactions t
            INNER JOIN treasury.cash_bank_accounts a ON a.id = t.cash_bank_account_id
            ORDER BY t.recorded_at_utc DESC
            LIMIT @lim;
            """;
        cmd.Parameters.AddWithValue("lim", safeLimit);

        var list = new List<CashTransactionListItemDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new CashTransactionListItemDto(
                reader.GetGuid(0),
                reader.GetString(1),
                DateOnly.FromDateTime(reader.GetDateTime(2)),
                reader.GetString(3),
                reader.GetGuid(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetDecimal(7),
                reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetGuid(9),
                reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetString(11),
                reader.GetFieldValue<DateTimeOffset>(12)));
        }

        return list;
    }

    public async Task<CashBankAccountDto> GetAccountByCodeAsync(string accountCode, CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, account_code, account_name, account_kind, bank_name, masked_account_number,
                   gl_account_id, gl_system_role, opening_balance, current_balance, is_active
            FROM treasury.cash_bank_accounts
            WHERE account_code = @code;
            """;
        cmd.Parameters.AddWithValue("code", accountCode.Trim().ToUpperInvariant());

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new NotFoundDomainException($"Treasury account '{accountCode}' was not found.");
        }

        return ReadAccount(reader);
    }

    public async Task<CashBankAccountDto> GetAccountByIdAsync(Guid accountId, CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, account_code, account_name, account_kind, bank_name, masked_account_number,
                   gl_account_id, gl_system_role, opening_balance, current_balance, is_active
            FROM treasury.cash_bank_accounts
            WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("id", accountId);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new NotFoundDomainException($"Treasury account '{accountId}' was not found.");
        }

        return ReadAccount(reader);
    }

    public async Task<CashTransactionDto> GetTransactionByIdAsync(Guid transactionId, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, reference_no, business_date, direction, cash_bank_account_id, amount, counterparty_name,
                   member_id, source_module, source_event_id, or_cv_ref, journal_entry_id, recorded_at_utc
            FROM treasury.cash_transactions
            WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("id", transactionId);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new NotFoundDomainException($"Treasury cash transaction '{transactionId}' was not found.");
        }

        return ReadTransaction(reader);
    }

    public async Task<CashTransactionDto?> FindTransactionBySourceEventIdAsync(string sourceEventId, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, reference_no, business_date, direction, cash_bank_account_id, amount, counterparty_name,
                   member_id, source_module, source_event_id, or_cv_ref, journal_entry_id, recorded_at_utc
            FROM treasury.cash_transactions
            WHERE source_event_id = @seid
            ORDER BY recorded_at_utc DESC
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("seid", sourceEventId);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadTransaction(reader) : null;
    }

    public async Task<CashTransactionDto> RecordMovementInActiveTxAsync(RecordTreasuryMovementCommand command, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireAuthenticated();
        var amt = Money.Php(command.Amount).Amount;
        if (amt <= 0m)
        {
            throw new DomainRuleException("INVALID_TREASURY_AMOUNT", "Treasury movement amount must be positive.");
        }

        // Canonical row lock on treasury.cash_bank_accounts
        var account = await LockAccountForUpdateAsync(command.CashBankAccountId, cancellationToken);
        var isOutflow = command.Direction is "DISBURSEMENT" or "TRANSFER_OUT";
        var delta = isOutflow ? -amt : amt;
        var nextBalance = account.CurrentBalance + delta;

        if (isOutflow && !command.AllowNegativeBalance && nextBalance < 0m)
        {
            throw new DomainRuleException(
                "INSUFFICIENT_TREASURY_BALANCE",
                $"Account '{account.AccountName}' has balance {account.CurrentBalance:N2}, insufficient for outflow {amt:N2}.");
        }

        await using (var updCmd = unitOfWork.Connection.CreateCommand())
        {
            updCmd.Transaction = unitOfWork.CurrentTransaction;
            updCmd.CommandText = command.Direction == "OPENING"
                ? "UPDATE treasury.cash_bank_accounts SET opening_balance = opening_balance + @amt, current_balance = @next WHERE id = @id;"
                : "UPDATE treasury.cash_bank_accounts SET current_balance = @next WHERE id = @id;";
            updCmd.Parameters.AddWithValue("amt", amt);
            updCmd.Parameters.AddWithValue("next", nextBalance);
            updCmd.Parameters.AddWithValue("id", account.Id);
            await updCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        return await InsertCashTransactionRowAsync(
            account.Id, command.BusinessDate, command.Direction, amt, command.CounterpartyName,
            command.MemberId, command.SourceModule, command.SourceEventId, command.OrCvRef,
            command.JournalEntryId, actor.UserId, cancellationToken);
    }

    public async Task<CashTransactionDto> RecordStandaloneReceiptAsync(
        Guid cashBankAccountId,
        DateOnly businessDate,
        decimal amount,
        string creditSystemRole,
        string counterpartyName,
        string description,
        string? orRef,
        CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        EnsureNotProtectedControlRole(creditSystemRole, "standalone cash receipt");
        var amt = Money.Php(amount).Amount;
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var account = await LockAccountForUpdateAsync(cashBankAccountId, cancellationToken);
            var eventId = Guid.NewGuid().ToString();
            if (!string.IsNullOrWhiteSpace(orRef))
            {
                await serialRegistry.RegisterPhysicalSerialInActiveTxAsync(
                    PhysicalSerialTypes.BirOr, orRef, "Treasury", eventId, cancellationToken);
            }

            var jv = await accountingGl.PostOperationalEntryInActiveTxAsync(new PostJournalCommand(
                businessDate,
                description,
                "Treasury",
                "CashReceipt",
                eventId,
                [
                    new JournalLineInput(account.GlAccountId, null, amt, 0m, Memo: description),
                    new JournalLineInput(null, creditSystemRole, 0m, amt, Memo: description)
                ]), cancellationToken);

            var tx = await RecordMovementInActiveTxAsync(new RecordTreasuryMovementCommand(
                account.Id, businessDate, "RECEIPT", amt, counterpartyName, "Treasury", eventId,
                OrCvRef: orRef, JournalEntryId: jv.Id), cancellationToken);

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Treasury",
                "RecordCashReceipt",
                "CashTransaction",
                tx.Id.ToString(),
                $"Cash receipt {tx.ReferenceNo}: +{amt:N2} into {account.AccountName} (JV {jv.VoucherNo}).",
                ReferenceNo: orRef ?? tx.ReferenceNo), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return tx;
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<CashTransactionDto> RecordStandaloneDisbursementAsync(
        Guid cashBankAccountId,
        DateOnly businessDate,
        decimal amount,
        string debitSystemRole,
        string payeeName,
        string description,
        string? cvRef,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        EnsureNotProtectedControlRole(debitSystemRole, "standalone cash disbursement");
        var amt = Money.Php(amount).Amount;

        var approvalMatrix = await policyService.GetApprovalMatrixAsync(cancellationToken);
        if (amt >= approvalMatrix.HighValueDisbursementThreshold &&
            !actor.IsInRole(CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin))
        {
            throw new ForbiddenOperationException(
                $"High-value disbursement ({amt:N2} >= {approvalMatrix.HighValueDisbursementThreshold:N2}) requires Branch Head or System Admin authority.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var account = await LockAccountForUpdateAsync(cashBankAccountId, cancellationToken);
            var eventId = Guid.NewGuid().ToString();
            if (!string.IsNullOrWhiteSpace(cvRef))
            {
                await serialRegistry.RegisterPhysicalSerialInActiveTxAsync(
                    PhysicalSerialTypes.CashVoucher, cvRef, "Treasury", eventId, cancellationToken);
            }

            var jv = await accountingGl.PostOperationalEntryInActiveTxAsync(new PostJournalCommand(
                businessDate,
                description,
                "Treasury",
                "CashDisbursement",
                eventId,
                [
                    new JournalLineInput(null, debitSystemRole, amt, 0m, Memo: description),
                    new JournalLineInput(account.GlAccountId, null, 0m, amt, Memo: description)
                ]), cancellationToken);

            var tx = await RecordMovementInActiveTxAsync(new RecordTreasuryMovementCommand(
                account.Id, businessDate, "DISBURSEMENT", amt, payeeName, "Treasury", eventId,
                OrCvRef: cvRef, JournalEntryId: jv.Id), cancellationToken);

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Treasury",
                "RecordCashDisbursement",
                "CashTransaction",
                tx.Id.ToString(),
                $"Cash disbursement {tx.ReferenceNo}: -{amt:N2} from {account.AccountName} to {payeeName} (JV {jv.VoucherNo}).",
                ReferenceNo: cvRef ?? tx.ReferenceNo), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return tx;
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<(CashTransactionDto OutTx, CashTransactionDto InTx, Guid JournalEntryId)> RecordInterAccountTransferAsync(
        Guid fromAccountId,
        Guid toAccountId,
        DateOnly businessDate,
        decimal amount,
        string? slipRef,
        string remarks,
        CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        if (fromAccountId == toAccountId)
        {
            throw new DomainRuleException("SAME_TRANSFER_ACCOUNT", "Source and destination cash/bank accounts must be different.");
        }

        var amt = Money.Php(amount).Amount;
        if (amt <= 0m)
        {
            throw new DomainRuleException("INVALID_TRANSFER_AMOUNT", "Transfer amount must be positive.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            // Canonical deterministic lock order by ID ascending prevents deadlocks
            var orderedIds = new[] { fromAccountId, toAccountId }.OrderBy(id => id).ToArray();
            var firstLocked = await LockAccountForUpdateAsync(orderedIds[0], cancellationToken);
            var secondLocked = await LockAccountForUpdateAsync(orderedIds[1], cancellationToken);

            var fromAcc = firstLocked.Id == fromAccountId ? firstLocked : secondLocked;
            var toAcc = firstLocked.Id == toAccountId ? firstLocked : secondLocked;

            if (fromAcc.CurrentBalance < amt)
            {
                throw new DomainRuleException(
                    "INSUFFICIENT_TRANSFER_FUNDS",
                    $"Insufficient balance in '{fromAcc.AccountName}' ({fromAcc.CurrentBalance:N2}) for transfer of {amt:N2}.");
            }

            var eventId = Guid.NewGuid().ToString();
            var desc = string.IsNullOrWhiteSpace(remarks)
                ? $"Inter-account transfer: {fromAcc.AccountName} -> {toAcc.AccountName}"
                : remarks.Trim();

            // Inter-account transfer is strictly Asset -> Asset (never Income or Expense)
            var jv = await accountingGl.PostOperationalEntryInActiveTxAsync(new PostJournalCommand(
                businessDate,
                desc,
                "Treasury",
                "InterAccountTransfer",
                eventId,
                [
                    new JournalLineInput(toAcc.GlAccountId, null, amt, 0m, Memo: $"Transfer in from {fromAcc.AccountName}"),
                    new JournalLineInput(fromAcc.GlAccountId, null, 0m, amt, Memo: $"Transfer out to {toAcc.AccountName}")
                ]), cancellationToken);

            var outTx = await RecordMovementInActiveTxAsync(new RecordTreasuryMovementCommand(
                fromAcc.Id, businessDate, "TRANSFER_OUT", amt, toAcc.AccountName, "Treasury", eventId,
                OrCvRef: slipRef, JournalEntryId: jv.Id), cancellationToken);

            var inTx = await RecordMovementInActiveTxAsync(new RecordTreasuryMovementCommand(
                toAcc.Id, businessDate, "TRANSFER_IN", amt, fromAcc.AccountName, "Treasury", eventId,
                OrCvRef: slipRef, JournalEntryId: jv.Id), cancellationToken);

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Treasury",
                "InterAccountTransfer",
                "CashTransfer",
                eventId,
                $"Transferred {amt:N2} from {fromAcc.AccountName} to {toAcc.AccountName} (Slip: {slipRef ?? "N/A"}, JV {jv.VoucherNo}).",
                ReferenceNo: slipRef ?? jv.VoucherNo), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return (outTx, inTx, jv.Id);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<TreasuryReversalRequestDto> RequestTransactionReversalAsync(
        Guid transactionId,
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
            var tx = await GetTransactionByIdAsync(transactionId, cancellationToken);
            if (!string.Equals(tx.SourceModule, "Treasury", StringComparison.OrdinalIgnoreCase))
            {
                throw new DomainRuleException(
                    "USE_ORIGINATING_MODULE_REVERSAL",
                    $"Transaction '{tx.ReferenceNo}' originated from '{tx.SourceModule}' and must be reversed through that module to preserve subledger parity.");
            }

            if (tx.Direction == "OPENING")
            {
                throw new DomainRuleException("OPENING_TX_NOT_REVERSIBLE", "Opening balance cut-off transactions cannot be reversed.");
            }

            var reqId = Guid.NewGuid();
            var now = clock.UtcNow;
            try
            {
                await using var insCmd = unitOfWork.Connection.CreateCommand();
                insCmd.Transaction = unitOfWork.CurrentTransaction;
                insCmd.CommandText = """
                    INSERT INTO treasury.transaction_reversal_requests
                        (id, transaction_id, business_date, reason, status, prepared_by_user_id, created_at_utc)
                    VALUES
                        (@id, @txid, @bdate, @reason, 'PENDING_APPROVAL', @prep, @now);
                    """;
                insCmd.Parameters.AddWithValue("id", reqId);
                insCmd.Parameters.AddWithValue("txid", tx.Id);
                insCmd.Parameters.AddWithValue("bdate", businessDate);
                insCmd.Parameters.AddWithValue("reason", reason.Trim());
                insCmd.Parameters.AddWithValue("prep", actor.UserId);
                insCmd.Parameters.AddWithValue("now", now);
                await insCmd.ExecuteNonQueryAsync(cancellationToken);
            }
            catch (PostgresException ex) when (ex.SqlState == "23505")
            {
                throw new ConflictOperationException("REVERSAL_ALREADY_REQUESTED", $"Treasury transaction '{tx.ReferenceNo}' already has a pending or approved reversal.");
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Treasury",
                "RequestTreasuryReversal",
                "TreasuryReversalRequest",
                reqId.ToString(),
                $"Requested reversal for standalone Treasury {tx.Direction} {tx.ReferenceNo} ({tx.Amount:N2}): {reason.Trim()}.",
                ReferenceNo: tx.OrCvRef ?? tx.ReferenceNo), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return new TreasuryReversalRequestDto(reqId, tx.Id, businessDate, reason.Trim(), "PENDING_APPROVAL", actor.UserId, null, null, now, null);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<TreasuryReversalRequestDto> ApproveTransactionReversalAsync(Guid transactionId, CancellationToken cancellationToken)
    {
        var approver = actorContext.RequireRole(CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            TreasuryReversalRequestDto revReq;
            await using (var selCmd = unitOfWork.Connection.CreateCommand())
            {
                selCmd.Transaction = unitOfWork.CurrentTransaction;
                selCmd.CommandText = """
                    SELECT id, transaction_id, business_date, reason, status, prepared_by_user_id,
                           approved_by_user_id, reversal_journal_entry_id, created_at_utc, decided_at_utc
                    FROM treasury.transaction_reversal_requests
                    WHERE transaction_id = @txid AND status = 'PENDING_APPROVAL'
                    FOR UPDATE;
                    """;
                selCmd.Parameters.AddWithValue("txid", transactionId);
                await using var r = await selCmd.ExecuteReaderAsync(cancellationToken);
                if (!await r.ReadAsync(cancellationToken))
                {
                    throw new NotFoundDomainException($"No pending reversal request found for Treasury transaction '{transactionId}'.");
                }

                revReq = ReadTreasuryReversal(r);
            }

            var smallBranchOverride = await tenancyService.IsSmallBranchOverrideEnabledAsync(cancellationToken) &&
                                      approver.IsInRole(CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
            if (revReq.PreparedByUserId == approver.UserId && !smallBranchOverride)
            {
                throw new ForbiddenOperationException("Maker-checker violation: Treasury transaction reversal requires a second distinct approver (Bookkeeper / Branch Head).");
            }

            var origTx = await GetTransactionByIdAsync(transactionId, cancellationToken);
            if (!origTx.JournalEntryId.HasValue)
            {
                throw new DomainRuleException("MISSING_JOURNAL_ENTRY", $"Transaction '{origTx.ReferenceNo}' is not linked to a posted journal entry.");
            }

            // Load all Treasury rows belonging to this source_event_id (handles both single receipts/disbursements AND paired inter-account transfers!)
            var pairedRows = new List<CashTransactionDto>();
            await using (var pairCmd = unitOfWork.Connection.CreateCommand())
            {
                pairCmd.Transaction = unitOfWork.CurrentTransaction;
                pairCmd.CommandText = """
                    SELECT id, reference_no, business_date, direction, cash_bank_account_id, amount, counterparty_name,
                           member_id, source_module, source_event_id, or_cv_ref, journal_entry_id, recorded_at_utc
                    FROM treasury.cash_transactions
                    WHERE source_module = 'Treasury' AND source_event_id = @seid
                    ORDER BY cash_bank_account_id ASC;
                    """;
                pairCmd.Parameters.AddWithValue("seid", origTx.SourceEventId);
                await using var r = await pairCmd.ExecuteReaderAsync(cancellationToken);
                while (await r.ReadAsync(cancellationToken))
                {
                    pairedRows.Add(ReadTransaction(r));
                }
            }

            var revJv = await accountingGl.ReverseJournalEntryInActiveTxAsync(
                origTx.JournalEntryId.Value, revReq.BusinessDate, revReq.Reason, cancellationToken);

            // Reverse each Treasury movement in canonical cash_bank_account_id order
            foreach (var row in pairedRows.OrderBy(p => p.CashBankAccountId))
            {
                var oppositeDirection = row.Direction switch
                {
                    "RECEIPT" => "DISBURSEMENT",
                    "DISBURSEMENT" => "RECEIPT",
                    "TRANSFER_OUT" => "TRANSFER_IN",
                    "TRANSFER_IN" => "TRANSFER_OUT",
                    _ => throw new DomainRuleException("UNSUPPORTED_REVERSAL_DIRECTION", $"Cannot reverse direction '{row.Direction}'.")
                };

                var acc = await LockAccountForUpdateAsync(row.CashBankAccountId, cancellationToken);
                var delta = oppositeDirection is "RECEIPT" or "TRANSFER_IN" ? row.Amount : -row.Amount;
                var nextBal = acc.CurrentBalance + delta;
                if (nextBal < 0m)
                {
                    throw new DomainRuleException(
                        "INSUFFICIENT_TREASURY_BALANCE",
                        $"Cannot reverse transaction {row.ReferenceNo}: '{acc.AccountName}' balance ({acc.CurrentBalance:N2}) would drop below zero.");
                }

                await using (var updAcc = unitOfWork.Connection.CreateCommand())
                {
                    updAcc.Transaction = unitOfWork.CurrentTransaction;
                    updAcc.CommandText = "UPDATE treasury.cash_bank_accounts SET current_balance = @bal WHERE id = @id;";
                    updAcc.Parameters.AddWithValue("bal", nextBal);
                    updAcc.Parameters.AddWithValue("id", acc.Id);
                    await updAcc.ExecuteNonQueryAsync(cancellationToken);
                }

                await InsertCashTransactionRowAsync(
                    acc.Id, revReq.BusinessDate, oppositeDirection, row.Amount,
                    $"[REVERSAL] {row.CounterpartyName}", row.MemberId, "Treasury",
                    $"REV-{row.SourceEventId}", row.OrCvRef ?? row.ReferenceNo, revJv.Id, approver.UserId, cancellationToken);
            }

            // Permanently burn any linked physical BIR OR / CV serial as VOIDED
            await serialRegistry.VoidSerialBySourceInActiveTxAsync("Treasury", origTx.SourceEventId, revReq.Reason, cancellationToken);

            var now = clock.UtcNow;
            await using (var updRev = unitOfWork.Connection.CreateCommand())
            {
                updRev.Transaction = unitOfWork.CurrentTransaction;
                updRev.CommandText = """
                    UPDATE treasury.transaction_reversal_requests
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
                "Treasury",
                "ApproveTreasuryReversal",
                "TreasuryReversalRequest",
                revReq.Id.ToString(),
                $"Reversed Treasury {origTx.Direction} {origTx.ReferenceNo} ({origTx.Amount:N2}, {pairedRows.Count} leg(s), GL {revJv.VoucherNo}); physical serial permanently VOIDED.",
                ReferenceNo: origTx.OrCvRef ?? origTx.ReferenceNo,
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

    public async Task<IReadOnlyList<TreasuryReversalRequestDto>> ListTransactionReversalsAsync(string? status, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, transaction_id, business_date, reason, status, prepared_by_user_id,
                   approved_by_user_id, reversal_journal_entry_id, created_at_utc, decided_at_utc
            FROM treasury.transaction_reversal_requests
            WHERE (@st IS NULL OR status = @st)
            ORDER BY created_at_utc DESC
            LIMIT 200;
            """;
        var st = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();
        cmd.Parameters.Add(new NpgsqlParameter("st", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)st ?? DBNull.Value });

        var list = new List<TreasuryReversalRequestDto>();
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await r.ReadAsync(cancellationToken))
        {
            list.Add(ReadTreasuryReversal(r));
        }

        return list;
    }

    private static TreasuryReversalRequestDto ReadTreasuryReversal(NpgsqlDataReader r) =>
        new(
            r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<DateOnly>(2), r.GetString(3),
            r.GetString(4), r.GetGuid(5),
            r.IsDBNull(6) ? null : r.GetGuid(6),
            r.IsDBNull(7) ? null : r.GetGuid(7),
            r.GetFieldValue<DateTimeOffset>(8),
            r.IsDBNull(9) ? null : r.GetFieldValue<DateTimeOffset>(9));

    public async Task<IReadOnlyList<SubledgerParityCheckDto>> ComputeChecksAsync(
        Func<string, Task<decimal>> getGlBalanceByRoleAsync,
        CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = "SELECT account_name, gl_system_role, current_balance FROM treasury.cash_bank_accounts ORDER BY account_code;";

        var rows = new List<(string Name, string Role, decimal Bal)>();
        await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add((reader.GetString(0), reader.GetString(1), reader.GetDecimal(2)));
            }
        }

        var checks = new List<SubledgerParityCheckDto>();
        foreach (var row in rows)
        {
            var glBal = await getGlBalanceByRoleAsync(row.Role);
            var variance = row.Bal - glBal;
            checks.Add(new SubledgerParityCheckDto(
                $"Treasury: {row.Name}",
                row.Role,
                row.Bal,
                glBal,
                variance,
                variance == 0m));
        }

        return checks;
    }

    private async Task<CashBankAccountDto> LockAccountForUpdateAsync(Guid accountId, CancellationToken cancellationToken)
    {
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, account_code, account_name, account_kind, bank_name, masked_account_number,
                   gl_account_id, gl_system_role, opening_balance, current_balance, is_active
            FROM treasury.cash_bank_accounts
            WHERE id = @id
            FOR UPDATE;
            """;
        cmd.Parameters.AddWithValue("id", accountId);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new NotFoundDomainException($"Treasury account '{accountId}' was not found.");
        }

        var account = ReadAccount(reader);
        if (!account.IsActive)
        {
            throw new DomainRuleException("INACTIVE_TREASURY_ACCOUNT", $"Treasury account '{account.AccountName}' is inactive.");
        }

        return account;
    }

    private static void EnsureNotProtectedControlRole(string systemRole, string contextLabel)
    {
        if (string.IsNullOrWhiteSpace(systemRole) || ProtectedControlAccountRoles.Contains(systemRole.Trim()))
        {
            throw new DomainRuleException(
                "PROTECTED_CONTROL_ACCOUNT_ROLE",
                $"System role '{systemRole}' is a subledger or cash control account and cannot be posted directly via {contextLabel}. Use the owning subledger module.");
        }
    }

    private static CashTransactionDto ReadTransaction(NpgsqlDataReader reader) =>
        new(
            reader.GetGuid(0), reader.GetString(1), reader.GetFieldValue<DateOnly>(2),
            reader.GetString(3), reader.GetGuid(4), reader.GetDecimal(5), reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetGuid(7),
            reader.GetString(8), reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.IsDBNull(11) ? null : reader.GetGuid(11),
            reader.GetFieldValue<DateTimeOffset>(12));

    private async Task<CashTransactionDto> InsertCashTransactionRowAsync(
        Guid cashBankAccountId,
        DateOnly businessDate,
        string direction,
        decimal amount,
        string counterpartyName,
        Guid? memberId,
        string sourceModule,
        string sourceEventId,
        string? orCvRef,
        Guid? journalEntryId,
        Guid actorUserId,
        CancellationToken cancellationToken)
    {
        await using var seqCmd = unitOfWork.Connection.CreateCommand();
        seqCmd.Transaction = unitOfWork.CurrentTransaction;
        seqCmd.CommandText = "SELECT nextval('treasury.cash_tx_seq');";
        var seq = Convert.ToInt64(await seqCmd.ExecuteScalarAsync(cancellationToken));
        var refNo = $"TR-{businessDate:yyyy}-{seq:D5}";
        var id = Guid.NewGuid();
        var now = clock.UtcNow;

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            INSERT INTO treasury.cash_transactions
                (id, reference_no, business_date, direction, cash_bank_account_id, amount, counterparty_name,
                 member_id, source_module, source_event_id, or_cv_ref, journal_entry_id, recorded_by_user_id, recorded_at_utc)
            VALUES
                (@id, @refno, @bdate, @dir, @accid, @amt, @cp,
                 @mid, @smod, @seid, @orcv, @jeid, @uid, @now);
            """;
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("refno", refNo);
        cmd.Parameters.AddWithValue("bdate", businessDate);
        cmd.Parameters.AddWithValue("dir", direction);
        cmd.Parameters.AddWithValue("accid", cashBankAccountId);
        cmd.Parameters.AddWithValue("amt", amount);
        cmd.Parameters.AddWithValue("cp", counterpartyName);
        cmd.Parameters.AddWithValue("mid", (object?)memberId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("smod", sourceModule);
        cmd.Parameters.AddWithValue("seid", sourceEventId);
        cmd.Parameters.AddWithValue("orcv", (object?)orCvRef ?? DBNull.Value);
        cmd.Parameters.AddWithValue("jeid", (object?)journalEntryId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("uid", actorUserId);
        cmd.Parameters.AddWithValue("now", now);
        await cmd.ExecuteNonQueryAsync(cancellationToken);

        return new CashTransactionDto(id, refNo, businessDate, direction, cashBankAccountId, amount, counterpartyName,
            memberId, sourceModule, sourceEventId, orCvRef, journalEntryId, now);
    }

    public async Task<TreasuryDashboardStatsDto> GetDashboardStatsAsync(CancellationToken cancellationToken)
    {
        actorContext.RequireRole(
            CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead,
            CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT COALESCE(SUM(current_balance) FILTER (WHERE account_kind = 'CASH'), 0),
                   COALESCE(SUM(current_balance) FILTER (WHERE account_kind = 'BANK'), 0)
            FROM treasury.cash_bank_accounts
            WHERE is_active = TRUE;
            """;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
        await r.ReadAsync(cancellationToken);
        var cash = r.GetDecimal(0);
        var bank = r.GetDecimal(1);
        return new TreasuryDashboardStatsDto(cash, bank, cash + bank);
    }

    private static CashBankAccountDto ReadAccount(NpgsqlDataReader reader) =>
        new(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.GetGuid(6),
            reader.GetString(7),
            reader.GetDecimal(8),
            reader.GetDecimal(9),
            reader.GetBoolean(10));
}
