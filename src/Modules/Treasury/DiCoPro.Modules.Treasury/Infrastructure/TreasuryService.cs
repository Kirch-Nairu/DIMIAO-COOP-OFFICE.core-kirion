using System.Text.Json;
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

    public async Task<CashBankAccountDto> CreateCashBankAccountAsync(
        string accountCode,
        string accountName,
        string accountKind,
        string? bankName,
        string? maskedAccountNumber,
        Guid glAccountId,
        CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        var code = accountCode?.Trim().ToUpperInvariant() ?? string.Empty;
        var name = accountName?.Trim() ?? string.Empty;
        var kind = accountKind?.Trim().ToUpperInvariant() ?? string.Empty;

        if (code.Length < 2 || code.Length > 40)
            throw new DomainRuleException("INVALID_TREASURY_CODE", "Account code must be 2–40 characters.");
        if (name.Length < 2 || name.Length > 120)
            throw new DomainRuleException("INVALID_TREASURY_NAME", "Account name must be 2–120 characters.");
        if (kind is not ("CASH" or "BANK"))
            throw new DomainRuleException("INVALID_TREASURY_KIND", "Account kind must be CASH or BANK.");

        var glAccount = await accountingGl.GetAccountByIdAsync(glAccountId, cancellationToken);
        if (!glAccount.IsActive || glAccount.AccountType != "ASSET" || glAccount.NormalBalance != "DEBIT")
        {
            throw new DomainRuleException("INVALID_TREASURY_GL_ACCOUNT", "Treasury accounts must be mapped 1:1 to an active DEBIT-normal ASSET GL account.");
        }

        if (!string.IsNullOrWhiteSpace(glAccount.SystemRole) &&
            glAccount.SystemRole is not (SystemAccountRoles.CashOnHand or SystemAccountRoles.PettyCash or SystemAccountRoles.BankGeneral or SystemAccountRoles.BankSavings))
        {
            throw new DomainRuleException(
                "PROTECTED_CONTROL_ACCOUNT_ROLE",
                $"GL account '{glAccount.AccountCode} — {glAccount.AccountTitle}' has system role '{glAccount.SystemRole}' and cannot be bound as a Treasury cash/bank account.");
        }

        var existingGlBalance = await accountingGl.GetPostedAccountNetBalanceByIdAsync(glAccount.Id, cancellationToken);
        if (existingGlBalance != 0m)
        {
            throw new DomainRuleException(
                "NONZERO_GL_TREASURY_BINDING_BLOCKED",
                $"Cannot bind new zero-balance Treasury account to GL account '{glAccount.AccountCode}' while its posted GL balance is {existingGlBalance:N2}. Create a dedicated fresh Cash/Bank GL account first.");
        }

        var id = Guid.NewGuid();
        var glRole = glAccount.SystemRole ?? $"CUSTOM_TREASURY_{code}";
        var cleanBank = string.IsNullOrWhiteSpace(bankName) ? null : bankName.Trim();
        var cleanMasked = string.IsNullOrWhiteSpace(maskedAccountNumber) ? null : maskedAccountNumber.Trim();

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            try
            {
                await using var cmd = unitOfWork.Connection.CreateCommand();
                cmd.Transaction = unitOfWork.CurrentTransaction;
                cmd.CommandText = """
                    INSERT INTO treasury.cash_bank_accounts
                        (id, account_code, account_name, account_kind, bank_name, masked_account_number,
                         gl_account_id, gl_system_role, opening_balance, current_balance, is_active)
                    VALUES
                        (@id, @code, @name, @kind, @bank, @mask, @glid, @glrole, 0, 0, TRUE);
                    """;
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("code", code);
                cmd.Parameters.AddWithValue("name", name);
                cmd.Parameters.AddWithValue("kind", kind);
                cmd.Parameters.AddWithValue("bank", (object?)cleanBank ?? DBNull.Value);
                cmd.Parameters.AddWithValue("mask", (object?)cleanMasked ?? DBNull.Value);
                cmd.Parameters.AddWithValue("glid", glAccount.Id);
                cmd.Parameters.AddWithValue("glrole", glRole);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }
            catch (PostgresException ex) when (ex.SqlState == "23505")
            {
                throw new ConflictOperationException("DUPLICATE_TREASURY_ACCOUNT", $"Treasury account code '{code}' or GL account '{glAccount.AccountCode}' is already registered.");
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Treasury",
                "CreateCashBankAccount",
                "CashBankAccount",
                id.ToString(),
                $"Created {kind} treasury account {code} — {name} bound to GL {glAccount.AccountCode}.",
                ReferenceNo: code), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return new CashBankAccountDto(id, code, name, kind, cleanBank, cleanMasked, glAccount.Id, glRole, 0m, 0m, true);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<CashBankAccountDto> UpdateCashBankAccountAsync(
        Guid accountId,
        string accountName,
        string? bankName,
        string? maskedAccountNumber,
        bool isActive,
        CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        var name = accountName?.Trim() ?? string.Empty;
        if (name.Length < 2 || name.Length > 120)
            throw new DomainRuleException("INVALID_TREASURY_NAME", "Account name must be 2–120 characters.");

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            CashBankAccountDto existing;
            await using (var selCmd = unitOfWork.Connection.CreateCommand())
            {
                selCmd.Transaction = unitOfWork.CurrentTransaction;
                selCmd.CommandText = """
                    SELECT id, account_code, account_name, account_kind, bank_name, masked_account_number,
                           gl_account_id, gl_system_role, opening_balance, current_balance, is_active
                    FROM treasury.cash_bank_accounts
                    WHERE id = @id
                    FOR UPDATE;
                    """;
                selCmd.Parameters.AddWithValue("id", accountId);
                await using var r = await selCmd.ExecuteReaderAsync(cancellationToken);
                if (!await r.ReadAsync(cancellationToken))
                    throw new NotFoundDomainException($"Treasury account '{accountId}' was not found.");
                existing = ReadAccount(r);
            }

            if (!isActive && existing.CurrentBalance != 0m)
            {
                throw new DomainRuleException("NONZERO_BALANCE_DEACTIVATE_BLOCKED", $"Cannot deactivate '{existing.AccountName}' while balance is {existing.CurrentBalance:N2}. Transfer funds to zero first.");
            }

            var cleanBank = string.IsNullOrWhiteSpace(bankName) ? null : bankName.Trim();
            var cleanMasked = string.IsNullOrWhiteSpace(maskedAccountNumber) ? null : maskedAccountNumber.Trim();

            await using (var updCmd = unitOfWork.Connection.CreateCommand())
            {
                updCmd.Transaction = unitOfWork.CurrentTransaction;
                updCmd.CommandText = """
                    UPDATE treasury.cash_bank_accounts
                    SET account_name = @name, bank_name = @bank, masked_account_number = @mask, is_active = @active
                    WHERE id = @id;
                    """;
                updCmd.Parameters.AddWithValue("name", name);
                updCmd.Parameters.AddWithValue("bank", (object?)cleanBank ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("mask", (object?)cleanMasked ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("active", isActive);
                updCmd.Parameters.AddWithValue("id", accountId);
                await updCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Treasury",
                "UpdateCashBankAccount",
                "CashBankAccount",
                accountId.ToString(),
                $"Updated treasury account {existing.AccountCode} ({name}, active={isActive}).",
                ReferenceNo: existing.AccountCode), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return existing with { AccountName = name, BankName = cleanBank, MaskedAccountNumber = cleanMasked, IsActive = isActive };
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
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

    public async Task<bool> IsGlAccountBoundToTreasuryAsync(Guid glAccountId, CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = "SELECT EXISTS (SELECT 1 FROM treasury.cash_bank_accounts WHERE gl_account_id = @glid);";
        cmd.Parameters.AddWithValue("glid", glAccountId);
        return (bool)(await cmd.ExecuteScalarAsync(cancellationToken) ?? false);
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
        string? creditSystemRole,
        string counterpartyName,
        string description,
        string? orRef,
        CancellationToken cancellationToken,
        Guid? counterAccountId = null)
    {
        actorContext.RequireRole(CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        var counterAccount = await ResolveValidatedCounterAccountAsync(counterAccountId, creditSystemRole, "standalone cash receipt", cancellationToken);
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
                    new JournalLineInput(counterAccount.Id, null, 0m, amt, Memo: description)
                ]), cancellationToken);

            var tx = await RecordMovementInActiveTxAsync(new RecordTreasuryMovementCommand(
                account.Id, businessDate, "RECEIPT", amt, counterpartyName, "Treasury", eventId,
                OrCvRef: orRef, JournalEntryId: jv.Id), cancellationToken);

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Treasury",
                "RecordCashReceipt",
                "CashTransaction",
                tx.Id.ToString(),
                $"Cash receipt {tx.ReferenceNo}: +{amt:N2} into {account.AccountName} (Cr {counterAccount.AccountCode} {counterAccount.AccountTitle}, JV {jv.VoucherNo}).",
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
        string? debitSystemRole,
        string payeeName,
        string description,
        string? cvRef,
        CancellationToken cancellationToken,
        Guid? counterAccountId = null)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        var counterAccount = await ResolveValidatedCounterAccountAsync(counterAccountId, debitSystemRole, "standalone cash disbursement", cancellationToken);
        var amt = Money.Php(amount).Amount;

        var approvalMatrix = await policyService.GetApprovalMatrixAsync(cancellationToken);
        if (amt >= approvalMatrix.HighValueDisbursementThreshold &&
            !actor.IsInRole(CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin))
        {
            throw new ForbiddenOperationException(
                $"High-value disbursement ({amt:N2} >= {approvalMatrix.HighValueDisbursementThreshold:N2}) requires Branch Head approval. Submit via the High-Value Disbursement Approval Queue.");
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
                    new JournalLineInput(counterAccount.Id, null, amt, 0m, Memo: description),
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
                $"Cash disbursement {tx.ReferenceNo}: -{amt:N2} from {account.AccountName} to {payeeName} (Dr {counterAccount.AccountCode} {counterAccount.AccountTitle}, JV {jv.VoucherNo}).",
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

    public async Task<DisbursementRequestDto> RequestHighValueDisbursementAsync(
        Guid cashBankAccountId,
        DateOnly businessDate,
        decimal amount,
        Guid? counterAccountId,
        string? debitSystemRole,
        string payeeName,
        string description,
        string? cvRef,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        var counterAccount = await ResolveValidatedCounterAccountAsync(counterAccountId, debitSystemRole, "high-value disbursement request", cancellationToken);
        var amt = Money.Php(amount).Amount;
        if (amt <= 0m) throw new DomainRuleException("INVALID_TREASURY_AMOUNT", "Disbursement amount must be positive.");
        if (string.IsNullOrWhiteSpace(payeeName)) throw new DomainRuleException("PAYEE_REQUIRED", "Payee name is required.");
        if (string.IsNullOrWhiteSpace(description)) throw new DomainRuleException("DESCRIPTION_REQUIRED", "Disbursement particulars/description is required.");

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var account = await LockAccountForUpdateAsync(cashBankAccountId, cancellationToken);
            var id = Guid.NewGuid();
            var now = clock.UtcNow;
            var cleanCv = string.IsNullOrWhiteSpace(cvRef) ? null : cvRef.Trim();

            await using (var cmd = unitOfWork.Connection.CreateCommand())
            {
                cmd.Transaction = unitOfWork.CurrentTransaction;
                cmd.CommandText = """
                    INSERT INTO treasury.disbursement_requests
                        (id, cash_bank_account_id, business_date, amount, counter_account_id, payee_name, description, cv_ref,
                         status, prepared_by_user_id, created_at_utc)
                    VALUES
                        (@id, @accid, @bdate, @amt, @caid, @payee, @desc, @cv, 'PENDING_APPROVAL', @prep, @now);
                    """;
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("accid", account.Id);
                cmd.Parameters.AddWithValue("bdate", businessDate);
                cmd.Parameters.AddWithValue("amt", amt);
                cmd.Parameters.AddWithValue("caid", counterAccount.Id);
                cmd.Parameters.AddWithValue("payee", payeeName.Trim());
                cmd.Parameters.AddWithValue("desc", description.Trim());
                cmd.Parameters.AddWithValue("cv", (object?)cleanCv ?? DBNull.Value);
                cmd.Parameters.AddWithValue("prep", actor.UserId);
                cmd.Parameters.AddWithValue("now", now);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Treasury",
                "RequestHighValueDisbursement",
                "DisbursementRequest",
                id.ToString(),
                $"Submitted disbursement request {amt:N2} to {payeeName.Trim()} ({counterAccount.AccountCode} {counterAccount.AccountTitle}) for Branch Head approval.",
                ReferenceNo: cleanCv), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return new DisbursementRequestDto(id, account.Id, businessDate, amt, counterAccount.Id, payeeName.Trim(), description.Trim(), cleanCv,
                "PENDING_APPROVAL", actor.UserId, null, null, null, null, now, null);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<DisbursementRequestDto> ApproveDisbursementRequestAsync(Guid requestId, CancellationToken cancellationToken)
    {
        var approver = actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            DisbursementRequestDto req;
            await using (var selCmd = unitOfWork.Connection.CreateCommand())
            {
                selCmd.Transaction = unitOfWork.CurrentTransaction;
                selCmd.CommandText = """
                    SELECT id, cash_bank_account_id, business_date, amount, counter_account_id, payee_name, description, cv_ref,
                           status, prepared_by_user_id, approved_by_user_id, rejection_reason, cash_transaction_id, journal_entry_id,
                           created_at_utc, decided_at_utc
                    FROM treasury.disbursement_requests
                    WHERE id = @id
                    FOR UPDATE;
                    """;
                selCmd.Parameters.AddWithValue("id", requestId);
                await using var r = await selCmd.ExecuteReaderAsync(cancellationToken);
                if (!await r.ReadAsync(cancellationToken))
                    throw new NotFoundDomainException($"Disbursement request '{requestId}' was not found.");
                req = ReadDisbursementRequest(r);
            }

            if (req.Status != "PENDING_APPROVAL")
                throw new DomainRuleException("DISBURSEMENT_NOT_PENDING", $"Disbursement request is already '{req.Status}'.");

            var smallBranchOverride = await tenancyService.IsSmallBranchOverrideEnabledAsync(cancellationToken);
            if (req.PreparedByUserId == approver.UserId && !smallBranchOverride)
            {
                throw new ForbiddenOperationException("Maker-checker violation: high-value disbursement request must be approved by a second distinct Branch Head / Admin.");
            }

            var counterAccount = await ResolveValidatedCounterAccountAsync(req.CounterAccountId, null, "disbursement approval", cancellationToken);
            var account = await LockAccountForUpdateAsync(req.CashBankAccountId, cancellationToken);
            var eventId = $"DISB-REQ-{req.Id}";
            if (!string.IsNullOrWhiteSpace(req.CvRef))
            {
                await serialRegistry.RegisterPhysicalSerialInActiveTxAsync(
                    PhysicalSerialTypes.CashVoucher, req.CvRef, "Treasury", eventId, cancellationToken);
            }

            var jv = await accountingGl.PostOperationalEntryInActiveTxAsync(new PostJournalCommand(
                req.BusinessDate,
                req.Description,
                "Treasury",
                "CashDisbursement",
                eventId,
                [
                    new JournalLineInput(counterAccount.Id, null, req.Amount, 0m, Memo: req.Description),
                    new JournalLineInput(account.GlAccountId, null, 0m, req.Amount, Memo: req.Description)
                ]), cancellationToken);

            var tx = await RecordMovementInActiveTxAsync(new RecordTreasuryMovementCommand(
                account.Id, req.BusinessDate, "DISBURSEMENT", req.Amount, req.PayeeName, "Treasury", eventId,
                OrCvRef: req.CvRef, JournalEntryId: jv.Id), cancellationToken);

            var now = clock.UtcNow;
            await using (var updCmd = unitOfWork.Connection.CreateCommand())
            {
                updCmd.Transaction = unitOfWork.CurrentTransaction;
                updCmd.CommandText = """
                    UPDATE treasury.disbursement_requests
                    SET status = 'APPROVED', approved_by_user_id = @appr, cash_transaction_id = @txid,
                        journal_entry_id = @jeid, decided_at_utc = @now
                    WHERE id = @id;
                    """;
                updCmd.Parameters.AddWithValue("appr", approver.UserId);
                updCmd.Parameters.AddWithValue("txid", tx.Id);
                updCmd.Parameters.AddWithValue("jeid", jv.Id);
                updCmd.Parameters.AddWithValue("now", now);
                updCmd.Parameters.AddWithValue("id", req.Id);
                await updCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Treasury",
                "ApproveHighValueDisbursement",
                "DisbursementRequest",
                req.Id.ToString(),
                $"Approved high-value disbursement {tx.ReferenceNo}: -{req.Amount:N2} to {req.PayeeName} (Dr {counterAccount.AccountCode}, JV {jv.VoucherNo}).",
                ReferenceNo: req.CvRef ?? tx.ReferenceNo,
                OverrideUsed: req.PreparedByUserId == approver.UserId && smallBranchOverride), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return req with
            {
                Status = "APPROVED",
                ApprovedByUserId = approver.UserId,
                CashTransactionId = tx.Id,
                JournalEntryId = jv.Id,
                DecidedAtUtc = now
            };
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<DisbursementRequestDto> RejectDisbursementRequestAsync(Guid requestId, string reason, CancellationToken cancellationToken)
    {
        var approver = actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainRuleException("REJECTION_REASON_REQUIRED", "A documented rejection reason is required.");

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            DisbursementRequestDto req;
            await using (var selCmd = unitOfWork.Connection.CreateCommand())
            {
                selCmd.Transaction = unitOfWork.CurrentTransaction;
                selCmd.CommandText = """
                    SELECT id, cash_bank_account_id, business_date, amount, counter_account_id, payee_name, description, cv_ref,
                           status, prepared_by_user_id, approved_by_user_id, rejection_reason, cash_transaction_id, journal_entry_id,
                           created_at_utc, decided_at_utc
                    FROM treasury.disbursement_requests
                    WHERE id = @id
                    FOR UPDATE;
                    """;
                selCmd.Parameters.AddWithValue("id", requestId);
                await using var r = await selCmd.ExecuteReaderAsync(cancellationToken);
                if (!await r.ReadAsync(cancellationToken))
                    throw new NotFoundDomainException($"Disbursement request '{requestId}' was not found.");
                req = ReadDisbursementRequest(r);
            }

            if (req.Status != "PENDING_APPROVAL")
                throw new DomainRuleException("DISBURSEMENT_NOT_PENDING", $"Disbursement request is already '{req.Status}'.");

            var now = clock.UtcNow;
            var cleanReason = reason.Trim();
            await using (var updCmd = unitOfWork.Connection.CreateCommand())
            {
                updCmd.Transaction = unitOfWork.CurrentTransaction;
                updCmd.CommandText = """
                    UPDATE treasury.disbursement_requests
                    SET status = 'REJECTED', approved_by_user_id = @appr, rejection_reason = @reason, decided_at_utc = @now
                    WHERE id = @id;
                    """;
                updCmd.Parameters.AddWithValue("appr", approver.UserId);
                updCmd.Parameters.AddWithValue("reason", cleanReason);
                updCmd.Parameters.AddWithValue("now", now);
                updCmd.Parameters.AddWithValue("id", req.Id);
                await updCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Treasury",
                "RejectHighValueDisbursement",
                "DisbursementRequest",
                req.Id.ToString(),
                $"Rejected disbursement request {req.Amount:N2} to {req.PayeeName}: {cleanReason}.",
                ReferenceNo: req.CvRef), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return req with { Status = "REJECTED", ApprovedByUserId = approver.UserId, RejectionReason = cleanReason, DecidedAtUtc = now };
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<IReadOnlyList<DisbursementRequestDto>> ListDisbursementRequestsAsync(string? status, CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, cash_bank_account_id, business_date, amount, counter_account_id, payee_name, description, cv_ref,
                   status, prepared_by_user_id, approved_by_user_id, rejection_reason, cash_transaction_id, journal_entry_id,
                   created_at_utc, decided_at_utc
            FROM treasury.disbursement_requests
            WHERE (@st IS NULL OR status = @st)
            ORDER BY created_at_utc DESC
            LIMIT 200;
            """;
        var st = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();
        cmd.Parameters.Add(new NpgsqlParameter("st", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)st ?? DBNull.Value });

        var list = new List<DisbursementRequestDto>();
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await r.ReadAsync(cancellationToken))
            list.Add(ReadDisbursementRequest(r));
        return list;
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

            if (tx.SourceEventId.StartsWith("REV-", StringComparison.OrdinalIgnoreCase))
            {
                throw new DomainRuleException("REVERSAL_TX_NOT_REVERSIBLE", $"Transaction '{tx.ReferenceNo}' is already a compensating reversal entry and cannot be reversed again.");
            }

            // Guard paired inter-account transfer legs so neither leg can be reversed after its sibling was already requested/reversed
            await using (var pairRevChk = unitOfWork.Connection.CreateCommand())
            {
                pairRevChk.Transaction = unitOfWork.CurrentTransaction;
                pairRevChk.CommandText = """
                    SELECT EXISTS (
                        SELECT 1
                        FROM treasury.transaction_reversal_requests r
                        INNER JOIN treasury.cash_transactions ct ON ct.id = r.transaction_id
                        WHERE ct.source_module = 'Treasury'
                          AND ct.source_event_id = @seid
                          AND r.status IN ('PENDING_APPROVAL', 'APPROVED')
                    );
                    """;
                pairRevChk.Parameters.AddWithValue("seid", tx.SourceEventId);
                if ((bool)(await pairRevChk.ExecuteScalarAsync(cancellationToken) ?? false))
                {
                    throw new ConflictOperationException("REVERSAL_ALREADY_REQUESTED", $"Treasury event for '{tx.ReferenceNo}' already has a pending or approved reversal.");
                }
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

            if (origTx.SourceEventId.StartsWith("REV-", StringComparison.OrdinalIgnoreCase))
            {
                throw new DomainRuleException("REVERSAL_TX_NOT_REVERSIBLE", $"Transaction '{origTx.ReferenceNo}' is already a reversal entry.");
            }

            // Re-check no sibling leg of the same source_event_id has already been approved for reversal
            await using (var sibChk = unitOfWork.Connection.CreateCommand())
            {
                sibChk.Transaction = unitOfWork.CurrentTransaction;
                sibChk.CommandText = """
                    SELECT EXISTS (
                        SELECT 1
                        FROM treasury.transaction_reversal_requests r
                        INNER JOIN treasury.cash_transactions ct ON ct.id = r.transaction_id
                        WHERE ct.source_module = 'Treasury'
                          AND ct.source_event_id = @seid
                          AND r.status = 'APPROVED'
                    );
                    """;
                sibChk.Parameters.AddWithValue("seid", origTx.SourceEventId);
                if ((bool)(await sibChk.ExecuteScalarAsync(cancellationToken) ?? false))
                {
                    throw new ConflictOperationException("REVERSAL_ALREADY_APPROVED", $"Treasury event for '{origTx.ReferenceNo}' has already been reversed.");
                }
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

    public async Task<DailyCashCountDto> RecordDailyCashCountAsync(
        Guid cashBankAccountId,
        DateOnly businessDate,
        decimal physicalCountedAmount,
        string? denominationsJson,
        string? remarks,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        var physical = Money.Php(physicalCountedAmount).Amount;
        if (physical < 0m) throw new DomainRuleException("INVALID_CASH_COUNT", "Physical counted amount cannot be negative.");
        var denomJson = string.IsNullOrWhiteSpace(denominationsJson) ? "{}" : denominationsJson.Trim();
        try
        {
            using var _ = JsonDocument.Parse(denomJson);
        }
        catch (JsonException)
        {
            throw new DomainRuleException("INVALID_DENOMINATIONS_JSON", "Cash count denominations payload must be valid JSON.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var account = await GetAccountByIdAsync(cashBankAccountId, cancellationToken);
            var systemBook = account.CurrentBalance;
            var variance = physical - systemBook;
            var id = Guid.NewGuid();
            var now = clock.UtcNow;
            var cleanRemarks = string.IsNullOrWhiteSpace(remarks) ? null : remarks.Trim();

            await using (var cmd = unitOfWork.Connection.CreateCommand())
            {
                cmd.Transaction = unitOfWork.CurrentTransaction;
                cmd.CommandText = """
                    INSERT INTO treasury.cash_counts
                        (id, cash_bank_account_id, business_date, system_book_balance, physical_counted_amount, variance_amount,
                         denominations_jsonb, remarks, status, counted_by_user_id, counted_at_utc)
                    VALUES
                        (@id, @accid, @bdate, @sys, @phys, @var, @denom::jsonb, @rem, 'SUBMITTED', @uid, @now);
                    """;
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("accid", account.Id);
                cmd.Parameters.AddWithValue("bdate", businessDate);
                cmd.Parameters.AddWithValue("sys", systemBook);
                cmd.Parameters.AddWithValue("phys", physical);
                cmd.Parameters.AddWithValue("var", variance);
                cmd.Parameters.AddWithValue("denom", denomJson);
                cmd.Parameters.AddWithValue("rem", (object?)cleanRemarks ?? DBNull.Value);
                cmd.Parameters.AddWithValue("uid", actor.UserId);
                cmd.Parameters.AddWithValue("now", now);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Treasury",
                "RecordDailyCashCount",
                "DailyCashCount",
                id.ToString(),
                $"Daily physical cash count for {account.AccountName} on {businessDate:yyyy-MM-dd}: physical {physical:N2} vs book {systemBook:N2} (variance {variance:N2})."), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return new DailyCashCountDto(id, account.Id, businessDate, systemBook, physical, variance, denomJson, cleanRemarks, "SUBMITTED", actor.UserId, null, now, null);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<DailyCashCountDto> VerifyDailyCashCountAsync(Guid cashCountId, CancellationToken cancellationToken)
    {
        var verifier = actorContext.RequireRole(CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            DailyCashCountDto count;
            await using (var selCmd = unitOfWork.Connection.CreateCommand())
            {
                selCmd.Transaction = unitOfWork.CurrentTransaction;
                selCmd.CommandText = """
                    SELECT id, cash_bank_account_id, business_date, system_book_balance, physical_counted_amount, variance_amount,
                           denominations_jsonb::text, remarks, status, counted_by_user_id, verified_by_user_id, counted_at_utc, verified_at_utc
                    FROM treasury.cash_counts
                    WHERE id = @id
                    FOR UPDATE;
                    """;
                selCmd.Parameters.AddWithValue("id", cashCountId);
                await using var r = await selCmd.ExecuteReaderAsync(cancellationToken);
                if (!await r.ReadAsync(cancellationToken))
                    throw new NotFoundDomainException($"Cash count '{cashCountId}' was not found.");
                count = ReadCashCount(r);
            }

            if (count.Status == "VERIFIED")
                throw new ConflictOperationException("CASH_COUNT_ALREADY_VERIFIED", "Cash count has already been verified.");

            var smallBranchOverride = await tenancyService.IsSmallBranchOverrideEnabledAsync(cancellationToken) &&
                                      verifier.IsInRole(CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
            if (count.CountedByUserId == verifier.UserId && !smallBranchOverride)
                throw new ForbiddenOperationException("Maker-checker violation: daily cash count verification requires a second distinct officer.");

            var now = clock.UtcNow;
            await using (var updCmd = unitOfWork.Connection.CreateCommand())
            {
                updCmd.Transaction = unitOfWork.CurrentTransaction;
                updCmd.CommandText = "UPDATE treasury.cash_counts SET status = 'VERIFIED', verified_by_user_id = @ver, verified_at_utc = @now WHERE id = @id;";
                updCmd.Parameters.AddWithValue("ver", verifier.UserId);
                updCmd.Parameters.AddWithValue("now", now);
                updCmd.Parameters.AddWithValue("id", count.Id);
                await updCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Treasury",
                "VerifyDailyCashCount",
                "DailyCashCount",
                count.Id.ToString(),
                $"Verified daily cash count for {count.BusinessDate:yyyy-MM-dd} (variance {count.VarianceAmount:N2}).",
                OverrideUsed: count.CountedByUserId == verifier.UserId && smallBranchOverride), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return count with { Status = "VERIFIED", VerifiedByUserId = verifier.UserId, VerifiedAtUtc = now };
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<IReadOnlyList<DailyCashCountDto>> ListDailyCashCountsAsync(CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, cash_bank_account_id, business_date, system_book_balance, physical_counted_amount, variance_amount,
                   denominations_jsonb::text, remarks, status, counted_by_user_id, verified_by_user_id, counted_at_utc, verified_at_utc
            FROM treasury.cash_counts
            ORDER BY business_date DESC, counted_at_utc DESC
            LIMIT 100;
            """;
        var list = new List<DailyCashCountDto>();
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await r.ReadAsync(cancellationToken))
            list.Add(ReadCashCount(r));
        return list;
    }

    public async Task<BankReconciliationDto> CreateBankReconciliationAsync(
        Guid cashBankAccountId,
        DateOnly statementDate,
        decimal bankStatementBalance,
        decimal depositsInTransit,
        decimal outstandingChecks,
        string? notes,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        var stmtBal = Money.Php(bankStatementBalance).Amount;
        var dit = Money.Php(depositsInTransit).Amount;
        var oc = Money.Php(outstandingChecks).Amount;
        if (dit < 0m || oc < 0m)
            throw new DomainRuleException("INVALID_RECON_ADJUSTMENT", "Deposits in transit and outstanding checks cannot be negative.");

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var account = await GetAccountByIdAsync(cashBankAccountId, cancellationToken);
            var glBookBal = await accountingGl.GetPostedAccountNetBalanceByIdAsync(account.GlAccountId, cancellationToken, asOfDate: statementDate);
            var adjustedBank = stmtBal + dit - oc;
            var variance = adjustedBank - glBookBal;
            var id = Guid.NewGuid();
            var now = clock.UtcNow;
            var cleanNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();

            await using (var cmd = unitOfWork.Connection.CreateCommand())
            {
                cmd.Transaction = unitOfWork.CurrentTransaction;
                cmd.CommandText = """
                    INSERT INTO treasury.bank_reconciliations
                        (id, cash_bank_account_id, statement_date, bank_statement_balance, deposits_in_transit, outstanding_checks,
                         adjusted_bank_balance, gl_book_balance, variance_amount, notes, status, prepared_by_user_id, created_at_utc)
                    VALUES
                        (@id, @accid, @sdate, @sbal, @dit, @oc, @adj, @glbal, @var, @notes, 'DRAFT', @prep, @now);
                    """;
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("accid", account.Id);
                cmd.Parameters.AddWithValue("sdate", statementDate);
                cmd.Parameters.AddWithValue("sbal", stmtBal);
                cmd.Parameters.AddWithValue("dit", dit);
                cmd.Parameters.AddWithValue("oc", oc);
                cmd.Parameters.AddWithValue("adj", adjustedBank);
                cmd.Parameters.AddWithValue("glbal", glBookBal);
                cmd.Parameters.AddWithValue("var", variance);
                cmd.Parameters.AddWithValue("notes", (object?)cleanNotes ?? DBNull.Value);
                cmd.Parameters.AddWithValue("prep", actor.UserId);
                cmd.Parameters.AddWithValue("now", now);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Treasury",
                "CreateBankReconciliation",
                "BankReconciliation",
                id.ToString(),
                $"Prepared bank reconciliation for {account.AccountName} as of {statementDate:yyyy-MM-dd}: adjusted bank {adjustedBank:N2} vs GL {glBookBal:N2} (variance {variance:N2})."), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return new BankReconciliationDto(id, account.Id, statementDate, stmtBal, dit, oc, adjustedBank, glBookBal, variance, cleanNotes, "DRAFT", actor.UserId, null, now, null);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<BankReconciliationDto> ApproveBankReconciliationAsync(Guid reconciliationId, CancellationToken cancellationToken)
    {
        var approver = actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            BankReconciliationDto recon;
            await using (var selCmd = unitOfWork.Connection.CreateCommand())
            {
                selCmd.Transaction = unitOfWork.CurrentTransaction;
                selCmd.CommandText = """
                    SELECT id, cash_bank_account_id, statement_date, bank_statement_balance, deposits_in_transit, outstanding_checks,
                           adjusted_bank_balance, gl_book_balance, variance_amount, notes, status, prepared_by_user_id, approved_by_user_id,
                           created_at_utc, approved_at_utc
                    FROM treasury.bank_reconciliations
                    WHERE id = @id
                    FOR UPDATE;
                    """;
                selCmd.Parameters.AddWithValue("id", reconciliationId);
                await using var r = await selCmd.ExecuteReaderAsync(cancellationToken);
                if (!await r.ReadAsync(cancellationToken))
                    throw new NotFoundDomainException($"Bank reconciliation '{reconciliationId}' was not found.");
                recon = ReadBankReconciliation(r);
            }

            if (recon.Status == "APPROVED")
                throw new ConflictOperationException("BANK_RECON_ALREADY_APPROVED", "Bank reconciliation has already been approved.");

            var smallBranchOverride = await tenancyService.IsSmallBranchOverrideEnabledAsync(cancellationToken) &&
                                      approver.IsInRole(CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
            if (recon.PreparedByUserId == approver.UserId && !smallBranchOverride)
                throw new ForbiddenOperationException("Maker-checker violation: bank reconciliation approval requires a second distinct Branch Head / Audit Oversight officer.");

            var now = clock.UtcNow;
            await using (var updCmd = unitOfWork.Connection.CreateCommand())
            {
                updCmd.Transaction = unitOfWork.CurrentTransaction;
                updCmd.CommandText = "UPDATE treasury.bank_reconciliations SET status = 'APPROVED', approved_by_user_id = @appr, approved_at_utc = @now WHERE id = @id;";
                updCmd.Parameters.AddWithValue("appr", approver.UserId);
                updCmd.Parameters.AddWithValue("now", now);
                updCmd.Parameters.AddWithValue("id", recon.Id);
                await updCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Treasury",
                "ApproveBankReconciliation",
                "BankReconciliation",
                recon.Id.ToString(),
                $"Approved bank reconciliation as of {recon.StatementDate:yyyy-MM-dd} (variance {recon.VarianceAmount:N2}).",
                OverrideUsed: recon.PreparedByUserId == approver.UserId && smallBranchOverride), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return recon with { Status = "APPROVED", ApprovedByUserId = approver.UserId, ApprovedAtUtc = now };
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<IReadOnlyList<BankReconciliationDto>> ListBankReconciliationsAsync(CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, cash_bank_account_id, statement_date, bank_statement_balance, deposits_in_transit, outstanding_checks,
                   adjusted_bank_balance, gl_book_balance, variance_amount, notes, status, prepared_by_user_id, approved_by_user_id,
                   created_at_utc, approved_at_utc
            FROM treasury.bank_reconciliations
            ORDER BY statement_date DESC, created_at_utc DESC
            LIMIT 100;
            """;
        var list = new List<BankReconciliationDto>();
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await r.ReadAsync(cancellationToken))
            list.Add(ReadBankReconciliation(r));
        return list;
    }

    public async Task<IReadOnlyList<SubledgerParityCheckDto>> ComputeChecksAsync(
        Func<string, Task<decimal>> getGlBalanceByRoleAsync,
        CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = "SELECT account_name, gl_account_id, gl_system_role, current_balance FROM treasury.cash_bank_accounts ORDER BY account_code;";

        var rows = new List<(string Name, Guid GlAccountId, string Role, decimal Bal)>();
        await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add((reader.GetString(0), reader.GetGuid(1), reader.GetString(2), reader.GetDecimal(3)));
            }
        }

        var checks = new List<SubledgerParityCheckDto>();
        foreach (var row in rows)
        {
            var glBal = await accountingGl.GetPostedAccountNetBalanceByIdAsync(row.GlAccountId, cancellationToken);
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

    private async Task<ChartAccountDto> ResolveValidatedCounterAccountAsync(
        Guid? counterAccountId,
        string? systemRole,
        string contextLabel,
        CancellationToken cancellationToken)
    {
        ChartAccountDto acct;
        if (counterAccountId.HasValue)
        {
            acct = await accountingGl.GetAccountByIdAsync(counterAccountId.Value, cancellationToken);
            if (!acct.IsActive)
                throw new DomainRuleException("INACTIVE_GL_ACCOUNT", $"GL account '{acct.AccountCode}' is inactive.");
            if (!string.IsNullOrWhiteSpace(acct.SystemRole) && ProtectedControlAccountRoles.Contains(acct.SystemRole))
            {
                throw new DomainRuleException(
                    "PROTECTED_CONTROL_ACCOUNT_ROLE",
                    $"GL account '{acct.AccountCode} — {acct.AccountTitle}' is a subledger or cash control account and cannot be posted directly via {contextLabel}.");
            }
        }
        else
        {
            EnsureNotProtectedControlRole(systemRole ?? string.Empty, contextLabel);
            acct = await accountingGl.ResolveAccountByRoleAsync(systemRole!.Trim(), cancellationToken);
        }

        // Also block any GL account bound to a custom Treasury Cash/Bank account so transfers cannot be disguised as receipts/disbursements
        await unitOfWork.OpenAsync(cancellationToken);
        await using var chkCmd = unitOfWork.Connection.CreateCommand();
        chkCmd.Transaction = unitOfWork.CurrentTransaction;
        chkCmd.CommandText = "SELECT COUNT(*) FROM treasury.cash_bank_accounts WHERE gl_account_id = @glid;";
        chkCmd.Parameters.AddWithValue("glid", acct.Id);
        if (Convert.ToInt32(await chkCmd.ExecuteScalarAsync(cancellationToken)) > 0)
        {
            throw new DomainRuleException(
                "PROTECTED_CONTROL_ACCOUNT_ROLE",
                $"GL account '{acct.AccountCode} — {acct.AccountTitle}' is bound to a Treasury cash/bank account. Use Inter-Account Transfer instead.");
        }

        return acct;
    }

    private static DisbursementRequestDto ReadDisbursementRequest(NpgsqlDataReader r) =>
        new(
            r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<DateOnly>(2), r.GetDecimal(3), r.GetGuid(4),
            r.GetString(5), r.GetString(6),
            r.IsDBNull(7) ? null : r.GetString(7),
            r.GetString(8), r.GetGuid(9),
            r.IsDBNull(10) ? null : r.GetGuid(10),
            r.IsDBNull(11) ? null : r.GetString(11),
            r.IsDBNull(12) ? null : r.GetGuid(12),
            r.IsDBNull(13) ? null : r.GetGuid(13),
            r.GetFieldValue<DateTimeOffset>(14),
            r.IsDBNull(15) ? null : r.GetFieldValue<DateTimeOffset>(15));

    private static DailyCashCountDto ReadCashCount(NpgsqlDataReader r) =>
        new(
            r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<DateOnly>(2),
            r.GetDecimal(3), r.GetDecimal(4), r.GetDecimal(5), r.GetString(6),
            r.IsDBNull(7) ? null : r.GetString(7),
            r.GetString(8), r.GetGuid(9),
            r.IsDBNull(10) ? null : r.GetGuid(10),
            r.GetFieldValue<DateTimeOffset>(11),
            r.IsDBNull(12) ? null : r.GetFieldValue<DateTimeOffset>(12));

    private static BankReconciliationDto ReadBankReconciliation(NpgsqlDataReader r) =>
        new(
            r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<DateOnly>(2),
            r.GetDecimal(3), r.GetDecimal(4), r.GetDecimal(5), r.GetDecimal(6), r.GetDecimal(7), r.GetDecimal(8),
            r.IsDBNull(9) ? null : r.GetString(9),
            r.GetString(10), r.GetGuid(11),
            r.IsDBNull(12) ? null : r.GetGuid(12),
            r.GetFieldValue<DateTimeOffset>(13),
            r.IsDBNull(14) ? null : r.GetFieldValue<DateTimeOffset>(14));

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
