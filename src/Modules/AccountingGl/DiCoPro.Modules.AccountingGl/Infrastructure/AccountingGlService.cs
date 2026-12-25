using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.AccountingGl.Domain;
using DiCoPro.Modules.AuditPrivacy.Contracts;
using DiCoPro.Modules.PlatformTenancy.Contracts;
using DiCoPro.Modules.PolicyRules.Contracts;
using Npgsql;

namespace DiCoPro.Modules.AccountingGl.Infrastructure;

public sealed class AccountingGlService(
    IUnitOfWork unitOfWork,
    IBusinessClock clock,
    IActorContext actorContext,
    IPlatformTenancyService tenancyService,
    IPolicyRulesService policyService,
    IAuditPrivacyService auditService) : IAccountingGlService
{
    public async Task<IReadOnlyList<ChartAccountDto>> LoadCoaPresetAsync(string presetName, CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        if (presetName != CoaPresets.CdaMc202224 && presetName != CoaPresets.Legacy4DigitExtended)
        {
            throw new DomainRuleException("INVALID_COA_PRESET", $"Unknown COA preset '{presetName}'.");
        }

        var useLegacyPrimary = presetName == CoaPresets.Legacy4DigitExtended;
        var ownsTx = !unitOfWork.HasActiveTransaction;
        if (ownsTx) await unitOfWork.BeginTransactionAsync(cancellationToken);

        try
        {
            foreach (var seed in CoaPresetCatalog.AllAccounts)
            {
                var primaryCode = useLegacyPrimary ? seed.LegacyCode : seed.CdaCode;
                var legacyCode = seed.LegacyCode;

                await using var cmd = unitOfWork.Connection.CreateCommand();
                cmd.Transaction = unitOfWork.CurrentTransaction;
                cmd.CommandText = """
                    INSERT INTO accounting.chart_of_accounts
                        (id, account_code, legacy_account_code, account_title, account_type, normal_balance, system_role, is_active)
                    VALUES
                        (@id, @code, @lcode, @title, @atype, @nbal, @srole, TRUE)
                    ON CONFLICT (account_code) DO NOTHING;
                    """;
                cmd.Parameters.AddWithValue("id", Guid.NewGuid());
                cmd.Parameters.AddWithValue("code", primaryCode);
                cmd.Parameters.AddWithValue("lcode", legacyCode);
                cmd.Parameters.AddWithValue("title", seed.Title);
                cmd.Parameters.AddWithValue("atype", seed.AccountType);
                cmd.Parameters.AddWithValue("nbal", seed.NormalBalance);
                cmd.Parameters.AddWithValue("srole", (object?)seed.SystemRole ?? DBNull.Value);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            var office = await tenancyService.GetOfficeProfileAsync(cancellationToken);
            if (office.OnboardingState is OnboardingStates.Step1OfficeProfile or OnboardingStates.Step2Modules or OnboardingStates.Step3PolicySeed or OnboardingStates.Step4CoaPosting)
            {
                await tenancyService.AdvanceOnboardingStateAsync(OnboardingStates.Step5StaffRoles, null, cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "AccountingGl",
                "LoadCoaPreset",
                "ChartOfAccounts",
                presetName,
                $"Loaded Chart of Accounts preset '{presetName}' ({CoaPresetCatalog.AllAccounts.Count} accounts)."), cancellationToken);

            if (ownsTx) await unitOfWork.CommitAsync(cancellationToken);
            return await ListChartOfAccountsAsync(cancellationToken);
        }
        catch
        {
            if (ownsTx) await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<IReadOnlyList<ChartAccountDto>> ListChartOfAccountsAsync(CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, account_code, legacy_account_code, account_title, account_type, normal_balance, system_role, is_active
            FROM accounting.chart_of_accounts
            ORDER BY account_code ASC;
            """;

        var list = new List<ChartAccountDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(ReadAccount(reader));
        }

        return list;
    }

    public async Task<ChartAccountDto> ResolveAccountByRoleAsync(string systemRole, CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, account_code, legacy_account_code, account_title, account_type, normal_balance, system_role, is_active
            FROM accounting.chart_of_accounts
            WHERE system_role = @role AND is_active = TRUE
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("role", systemRole);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new NotFoundDomainException($"Active COA account with system role '{systemRole}' was not found. Load a COA preset first.");
        }

        return ReadAccount(reader);
    }

    public async Task<ChartAccountDto> GetAccountByIdAsync(Guid accountId, CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, account_code, legacy_account_code, account_title, account_type, normal_balance, system_role, is_active
            FROM accounting.chart_of_accounts
            WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("id", accountId);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new NotFoundDomainException($"COA account '{accountId}' was not found.");
        }

        return ReadAccount(reader);
    }

    public Task<JournalEntryDto> PostOperationalEntryInActiveTxAsync(PostJournalCommand command, CancellationToken cancellationToken) =>
        InsertJournalInActiveTxAsync(command, forceDraft: false, reversesJournalId: null, cancellationToken);

    public async Task<JournalEntryDto> ReverseJournalEntryInActiveTxAsync(
        Guid originalJournalEntryId,
        DateOnly businessDate,
        string reason,
        CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        var (original, _) = await GetJournalForUpdateAsync(originalJournalEntryId, cancellationToken);
        if (original.Status == "REVERSED")
        {
            throw new ConflictOperationException("JOURNAL_ALREADY_REVERSED", $"Journal '{original.VoucherNo}' has already been reversed.");
        }

        if (original.Status != "POSTED")
        {
            throw new DomainRuleException("JOURNAL_NOT_POSTED", $"Journal '{original.VoucherNo}' is in status '{original.Status}' and must be POSTED before coordinated reversal.");
        }

        var mirrorLines = new List<JournalLineInput>();
        await using (var lineCmd = unitOfWork.Connection.CreateCommand())
        {
            lineCmd.Transaction = unitOfWork.CurrentTransaction;
            lineCmd.CommandText = """
                SELECT account_id, member_id, loan_id, debit, credit, memo
                FROM accounting.journal_lines
                WHERE journal_entry_id = @jeid
                ORDER BY line_no ASC;
                """;
            lineCmd.Parameters.AddWithValue("jeid", original.Id);
            await using var r = await lineCmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                mirrorLines.Add(new JournalLineInput(
                    r.GetGuid(0),
                    null,
                    r.GetDecimal(4),
                    r.GetDecimal(3),
                    r.IsDBNull(1) ? null : r.GetGuid(1),
                    r.IsDBNull(2) ? null : r.GetGuid(2),
                    $"Reversal of {original.VoucherNo}: {(r.IsDBNull(5) ? reason : r.GetString(5))}"));
            }
        }

        await using (var markCmd = unitOfWork.Connection.CreateCommand())
        {
            markCmd.Transaction = unitOfWork.CurrentTransaction;
            markCmd.CommandText = "UPDATE accounting.journal_entries SET status = 'REVERSED' WHERE id = @id;";
            markCmd.Parameters.AddWithValue("id", original.Id);
            await markCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        return await InsertJournalInActiveTxAsync(new PostJournalCommand(
            businessDate,
            $"REVERSAL of {original.VoucherNo}: {reason.Trim()}",
            original.SourceModule,
            $"{original.SourceEventType}Reversal",
            $"REV-{original.Id}",
            mirrorLines,
            ForcePosted: true,
            AllowDraftStagingByPolicy: false), forceDraft: false, reversesJournalId: original.Id, cancellationToken);
    }

    private async Task<JournalEntryDto> InsertJournalInActiveTxAsync(
        PostJournalCommand command,
        bool forceDraft,
        Guid? reversesJournalId,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireAuthenticated();
        var (totalDr, totalCr) = CoaPresetCatalog.ValidateBalancedLines(command.Lines);

        var resolvedLines = new List<(Guid AccountId, decimal Debit, decimal Credit, Guid? MemberId, Guid? LoanId, string? Memo)>();
        foreach (var line in command.Lines)
        {
            ChartAccountDto account;
            if (line.AccountId.HasValue)
            {
                account = await GetAccountByIdAsync(line.AccountId.Value, cancellationToken);
                if (!account.IsActive)
                {
                    throw new DomainRuleException("INACTIVE_GL_ACCOUNT", $"GL account '{account.AccountCode}' is inactive.");
                }
            }
            else if (!string.IsNullOrWhiteSpace(line.SystemRole))
            {
                account = await ResolveAccountByRoleAsync(line.SystemRole, cancellationToken);
            }
            else
            {
                throw new DomainRuleException("ACCOUNT_REQUIRED", "Every journal line must specify AccountId or SystemRole.");
            }

            resolvedLines.Add((account.Id, Money.Php(line.Debit).Amount, Money.Php(line.Credit).Amount, line.MemberId, line.LoanId, line.Memo));
        }

        var status = forceDraft ? "DRAFT" : "POSTED";
        if (!forceDraft && !command.ForcePosted && command.AllowDraftStagingByPolicy)
        {
            var toggles = await policyService.GetOperatingTogglesAsync(cancellationToken);
            if (toggles.StageOperationalJournalsAsDraft)
            {
                status = "DRAFT";
            }
        }

        var jvId = Guid.NewGuid();
        var now = clock.UtcNow;
        var voucherNo = await GenerateVoucherNumberAsync(command.BusinessDate, cancellationToken);

        await using (var hdrCmd = unitOfWork.Connection.CreateCommand())
        {
            hdrCmd.Transaction = unitOfWork.CurrentTransaction;
            hdrCmd.CommandText = """
                INSERT INTO accounting.journal_entries
                    (id, voucher_no, business_date, description, source_module, source_event_type, source_event_id,
                     status, reverses_journal_entry_id, prepared_by_user_id, approved_by_user_id, recorded_at_utc, posted_at_utc)
                VALUES
                    (@id, @vno, @bdate, @desc, @smod, @stype, @seid,
                     'DRAFT', @revid, @prep, @appr, @now, NULL);
                """;
            hdrCmd.Parameters.AddWithValue("id", jvId);
            hdrCmd.Parameters.AddWithValue("vno", voucherNo);
            hdrCmd.Parameters.AddWithValue("bdate", command.BusinessDate);
            hdrCmd.Parameters.AddWithValue("desc", command.Description.Trim());
            hdrCmd.Parameters.AddWithValue("smod", command.SourceModule);
            hdrCmd.Parameters.AddWithValue("stype", command.SourceEventType);
            hdrCmd.Parameters.AddWithValue("seid", command.SourceEventId);
            hdrCmd.Parameters.AddWithValue("revid", (object?)reversesJournalId ?? DBNull.Value);
            hdrCmd.Parameters.AddWithValue("prep", actor.UserId);
            hdrCmd.Parameters.AddWithValue("appr", status == "POSTED" ? actor.UserId : DBNull.Value);
            hdrCmd.Parameters.AddWithValue("now", now);
            await hdrCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        var lineNo = 1;
        foreach (var line in resolvedLines)
        {
            await using var lineCmd = unitOfWork.Connection.CreateCommand();
            lineCmd.Transaction = unitOfWork.CurrentTransaction;
            lineCmd.CommandText = """
                INSERT INTO accounting.journal_lines
                    (id, journal_entry_id, line_no, account_id, member_id, loan_id, debit, credit, memo)
                VALUES
                    (@id, @jeid, @lno, @aid, @mid, @lid, @dr, @cr, @memo);
                """;
            lineCmd.Parameters.AddWithValue("id", Guid.NewGuid());
            lineCmd.Parameters.AddWithValue("jeid", jvId);
            lineCmd.Parameters.AddWithValue("lno", lineNo++);
            lineCmd.Parameters.AddWithValue("aid", line.AccountId);
            lineCmd.Parameters.AddWithValue("mid", (object?)line.MemberId ?? DBNull.Value);
            lineCmd.Parameters.AddWithValue("lid", (object?)line.LoanId ?? DBNull.Value);
            lineCmd.Parameters.AddWithValue("dr", line.Debit);
            lineCmd.Parameters.AddWithValue("cr", line.Credit);
            lineCmd.Parameters.AddWithValue("memo", (object?)line.Memo ?? DBNull.Value);
            await lineCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        DateTimeOffset? postedAt = null;
        if (status == "POSTED")
        {
            postedAt = now;
            await using var postCmd = unitOfWork.Connection.CreateCommand();
            postCmd.Transaction = unitOfWork.CurrentTransaction;
            postCmd.CommandText = "UPDATE accounting.journal_entries SET status = 'POSTED', posted_at_utc = @now WHERE id = @id;";
            postCmd.Parameters.AddWithValue("now", now);
            postCmd.Parameters.AddWithValue("id", jvId);
            await postCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        return new JournalEntryDto(jvId, voucherNo, command.BusinessDate, command.Description.Trim(),
            command.SourceModule, command.SourceEventType, command.SourceEventId, status, reversesJournalId, totalDr, totalCr, now, postedAt);
    }

    public async Task<JournalEntryDto> CreateManualDraftJournalAsync(
        DateOnly businessDate,
        string description,
        IReadOnlyList<JournalLineInput> lines,
        CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        CoaPresetCatalog.ValidateBalancedLines(lines);

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var entry = await InsertJournalInActiveTxAsync(new PostJournalCommand(
                businessDate,
                description,
                "AccountingGl",
                "ManualJournal",
                Guid.NewGuid().ToString(),
                lines,
                ForcePosted: false,
                AllowDraftStagingByPolicy: false), forceDraft: true, reversesJournalId: null, cancellationToken);

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "AccountingGl",
                "CreateManualJournalDraft",
                "JournalEntry",
                entry.Id.ToString(),
                $"Prepared manual draft journal {entry.VoucherNo} ({entry.TotalDebits:N2}).",
                ReferenceNo: entry.VoucherNo), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return entry;
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<JournalEntryDto> PostDraftJournalAsync(Guid journalId, CancellationToken cancellationToken)
    {
        var approver = actorContext.RequireRole(CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var (entry, preparedBy) = await GetJournalForUpdateAsync(journalId, cancellationToken);
            if (entry.Status != "DRAFT")
            {
                throw new DomainRuleException("JOURNAL_NOT_DRAFT", $"Journal '{entry.VoucherNo}' is '{entry.Status}' and cannot be posted.");
            }

            var smallBranchOverride = await tenancyService.IsSmallBranchOverrideEnabledAsync(cancellationToken);
            if (preparedBy == approver.UserId && !smallBranchOverride)
            {
                throw new ForbiddenOperationException("Maker-checker violation: manual/draft journal must be posted by a second distinct user.");
            }

            var now = clock.UtcNow;
            await using (var postCmd = unitOfWork.Connection.CreateCommand())
            {
                postCmd.Transaction = unitOfWork.CurrentTransaction;
                postCmd.CommandText = """
                    UPDATE accounting.journal_entries
                    SET status = 'POSTED', approved_by_user_id = @appr, posted_at_utc = @now
                    WHERE id = @id;
                    """;
                postCmd.Parameters.AddWithValue("appr", approver.UserId);
                postCmd.Parameters.AddWithValue("now", now);
                postCmd.Parameters.AddWithValue("id", journalId);
                await postCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            // If this draft is a manual reversal, atomically mark the reversed original journal as REVERSED upon approval!
            if (entry.ReversesJournalEntryId.HasValue)
            {
                var (orig, _) = await GetJournalForUpdateAsync(entry.ReversesJournalEntryId.Value, cancellationToken);
                if (orig.Status != "POSTED")
                {
                    throw new DomainRuleException("ORIGINAL_ALREADY_REVERSED", $"Target journal '{orig.VoucherNo}' is already '{orig.Status}'.");
                }

                await using var markOrigCmd = unitOfWork.Connection.CreateCommand();
                markOrigCmd.Transaction = unitOfWork.CurrentTransaction;
                markOrigCmd.CommandText = "UPDATE accounting.journal_entries SET status = 'REVERSED' WHERE id = @orig;";
                markOrigCmd.Parameters.AddWithValue("orig", orig.Id);
                await markOrigCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            var updated = entry with { Status = "POSTED", PostedAtUtc = now };
            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "AccountingGl",
                "PostDraftJournal",
                "JournalEntry",
                journalId.ToString(),
                $"Posted draft journal {entry.VoucherNo} (Dr/Cr {entry.TotalDebits:N2}).",
                ReferenceNo: entry.VoucherNo,
                OverrideUsed: preparedBy == approver.UserId && smallBranchOverride), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return updated;
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<JournalEntryDto> ReversePostedJournalAsync(Guid journalId, string reason, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new DomainRuleException("REVERSAL_REASON_REQUIRED", "Reversal reason is required.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var (original, _) = await GetJournalForUpdateAsync(journalId, cancellationToken);
            if (original.Status != "POSTED")
            {
                throw new DomainRuleException("ONLY_POSTED_REVERSIBLE", $"Journal '{original.VoucherNo}' is '{original.Status}' and cannot be reversed.");
            }

            if (!string.Equals(original.SourceModule, "AccountingGl", StringComparison.OrdinalIgnoreCase))
            {
                throw new DomainRuleException(
                    "SUBLEDGER_REVERSAL_BLOCKED",
                    $"Journal '{original.VoucherNo}' originates from subledger module '{original.SourceModule}' and cannot be reversed directly in GL without breaking subledger parity.");
            }

            var mirrorLines = new List<JournalLineInput>();
            await using (var lineCmd = unitOfWork.Connection.CreateCommand())
            {
                lineCmd.Transaction = unitOfWork.CurrentTransaction;
                lineCmd.CommandText = "SELECT account_id, member_id, loan_id, debit, credit, memo FROM accounting.journal_lines WHERE journal_entry_id = @id ORDER BY line_no;";
                lineCmd.Parameters.AddWithValue("id", journalId);
                await using var reader = await lineCmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    mirrorLines.Add(new JournalLineInput(
                        reader.GetGuid(0),
                        null,
                        reader.GetDecimal(4),
                        reader.GetDecimal(3),
                        reader.IsDBNull(1) ? null : reader.GetGuid(1),
                        reader.IsDBNull(2) ? null : reader.GetGuid(2),
                        $"Reversal of {original.VoucherNo}"));
                }
            }

            // Stage manual reversal as DRAFT requiring maker-checker PostDraftJournalAsync approval!
            var reversalDraft = await InsertJournalInActiveTxAsync(new PostJournalCommand(
                clock.BusinessDate,
                $"REVERSAL of {original.VoucherNo}: {reason.Trim()}",
                "AccountingGl",
                "JournalReversal",
                $"REV-{original.Id}",
                mirrorLines,
                ForcePosted: false,
                AllowDraftStagingByPolicy: false), forceDraft: true, reversesJournalId: original.Id, cancellationToken);

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "AccountingGl",
                "DraftJournalReversal",
                "JournalEntry",
                reversalDraft.Id.ToString(),
                $"Prepared reversal draft {reversalDraft.VoucherNo} for {original.VoucherNo} ({actor.Username}): {reason.Trim()}",
                ReferenceNo: reversalDraft.VoucherNo), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return reversalDraft;
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<decimal> GetPostedAccountNetBalanceByRoleAsync(string systemRole, CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        // CRITICAL: Filter CASE WHEN j.status IN ('POSTED','REVERSED') so DRAFT journal lines are NEVER included in GL parity!
        cmd.CommandText = """
            SELECT a.normal_balance,
                   COALESCE(SUM(CASE WHEN j.status IN ('POSTED', 'REVERSED') THEN l.debit ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN j.status IN ('POSTED', 'REVERSED') THEN l.credit ELSE 0 END), 0)
            FROM accounting.chart_of_accounts a
            LEFT JOIN accounting.journal_lines l ON l.account_id = a.id
            LEFT JOIN accounting.journal_entries j ON j.id = l.journal_entry_id
            WHERE a.system_role = @role
            GROUP BY a.normal_balance;
            """;
        cmd.Parameters.AddWithValue("role", systemRole);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return 0m;
        }

        var normal = reader.GetString(0);
        var dr = reader.GetDecimal(1);
        var cr = reader.GetDecimal(2);
        return normal == "DEBIT" ? dr - cr : cr - dr;
    }

    public async Task<TrialBalanceReportDto> GetTrialBalanceAsync(CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT a.id, a.account_code, a.legacy_account_code, a.account_title, a.account_type, a.system_role,
                   COALESCE(SUM(CASE WHEN j.status IN ('POSTED', 'REVERSED') THEN l.debit ELSE 0 END), 0) AS total_dr,
                   COALESCE(SUM(CASE WHEN j.status IN ('POSTED', 'REVERSED') THEN l.credit ELSE 0 END), 0) AS total_cr
            FROM accounting.chart_of_accounts a
            LEFT JOIN accounting.journal_lines l ON l.account_id = a.id
            LEFT JOIN accounting.journal_entries j ON j.id = l.journal_entry_id
            GROUP BY a.id, a.account_code, a.legacy_account_code, a.account_title, a.account_type, a.system_role
            ORDER BY a.account_code ASC;
            """;

        var rows = new List<TrialBalanceRowDto>();
        await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var dr = reader.GetDecimal(6);
                var cr = reader.GetDecimal(7);
                rows.Add(new TrialBalanceRowDto(
                    reader.GetGuid(0),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    dr,
                    cr,
                    dr - cr));
            }
        }

        await using var draftCmd = unitOfWork.Connection.CreateCommand();
        draftCmd.Transaction = unitOfWork.CurrentTransaction;
        draftCmd.CommandText = "SELECT COUNT(*) FROM accounting.journal_entries WHERE status = 'DRAFT';";
        var draftCount = Convert.ToInt32(await draftCmd.ExecuteScalarAsync(cancellationToken));

        var totalDr = rows.Sum(r => r.TotalDebits);
        var totalCr = rows.Sum(r => r.TotalCredits);
        var diff = totalDr - totalCr;

        return new TrialBalanceReportDto(clock.BusinessDate, totalDr, totalCr, diff, diff == 0m, draftCount, rows);
    }

    public async Task<IReadOnlyList<JournalEntryDto>> ListJournalsAsync(int limit, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT j.id, j.voucher_no, j.business_date, j.description, j.source_module, j.source_event_type,
                   j.source_event_id, j.status, j.reverses_journal_entry_id,
                   COALESCE(SUM(l.debit), 0), COALESCE(SUM(l.credit), 0), j.recorded_at_utc, j.posted_at_utc
            FROM accounting.journal_entries j
            LEFT JOIN accounting.journal_lines l ON l.journal_entry_id = j.id
            GROUP BY j.id
            ORDER BY j.recorded_at_utc DESC
            LIMIT @lim;
            """;
        cmd.Parameters.AddWithValue("lim", Math.Clamp(limit, 1, 200));

        var list = new List<JournalEntryDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new JournalEntryDto(
                reader.GetGuid(0), reader.GetString(1), reader.GetFieldValue<DateOnly>(2),
                reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6),
                reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetGuid(8),
                reader.GetDecimal(9), reader.GetDecimal(10),
                reader.GetFieldValue<DateTimeOffset>(11),
                reader.IsDBNull(12) ? null : reader.GetFieldValue<DateTimeOffset>(12)));
        }

        return list;
    }

    private async Task<(JournalEntryDto Entry, Guid PreparedByUserId)> GetJournalForUpdateAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT j.id, j.voucher_no, j.business_date, j.description, j.source_module, j.source_event_type,
                   j.source_event_id, j.status, j.reverses_journal_entry_id, j.prepared_by_user_id,
                   j.recorded_at_utc, j.posted_at_utc
            FROM accounting.journal_entries j
            WHERE j.id = @id
            FOR UPDATE;
            """;
        cmd.Parameters.AddWithValue("id", id);

        Guid jid, prepBy;
        string vno, desc, smod, stype, seid, status;
        DateOnly bdate;
        Guid? revId;
        DateTimeOffset recAt;
        DateTimeOffset? postAt;

        await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
                throw new NotFoundDomainException($"Journal entry '{id}' was not found.");

            jid = reader.GetGuid(0);
            vno = reader.GetString(1);
            bdate = reader.GetFieldValue<DateOnly>(2);
            desc = reader.GetString(3);
            smod = reader.GetString(4);
            stype = reader.GetString(5);
            seid = reader.GetString(6);
            status = reader.GetString(7);
            revId = reader.IsDBNull(8) ? null : reader.GetGuid(8);
            prepBy = reader.GetGuid(9);
            recAt = reader.GetFieldValue<DateTimeOffset>(10);
            postAt = reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11);
        }

        await using var sumCmd = unitOfWork.Connection.CreateCommand();
        sumCmd.Transaction = unitOfWork.CurrentTransaction;
        sumCmd.CommandText = "SELECT COALESCE(SUM(debit), 0), COALESCE(SUM(credit), 0) FROM accounting.journal_lines WHERE journal_entry_id = @id;";
        sumCmd.Parameters.AddWithValue("id", id);
        await using var sr = await sumCmd.ExecuteReaderAsync(cancellationToken);
        await sr.ReadAsync(cancellationToken);
        var dr = sr.GetDecimal(0);
        var cr = sr.GetDecimal(1);

        return (new JournalEntryDto(jid, vno, bdate, desc, smod, stype, seid, status, revId, dr, cr, recAt, postAt), prepBy);
    }

    private async Task<string> GenerateVoucherNumberAsync(DateOnly bdate, CancellationToken cancellationToken)
    {
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = "SELECT nextval('accounting.jv_voucher_seq');";
        var seq = Convert.ToInt64(await cmd.ExecuteScalarAsync(cancellationToken));
        return $"JV-{bdate:yyyy}-{seq:D5}";
    }

    private static ChartAccountDto ReadAccount(NpgsqlDataReader reader) =>
        new(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.GetBoolean(7));
}

public sealed class SubledgerParityReportService(
    IAccountingGlService accountingGl,
    IEnumerable<ISubledgerParityProvider> parityProviders) : ISubledgerParityReportService
{
    public async Task<FullParityReportDto> GetFullParityReportAsync(CancellationToken cancellationToken)
    {
        var tb = await accountingGl.GetTrialBalanceAsync(cancellationToken);
        var checks = new List<SubledgerParityCheckDto>();
        foreach (var provider in parityProviders)
        {
            var providerChecks = await provider.ComputeChecksAsync(
                role => accountingGl.GetPostedAccountNetBalanceByRoleAsync(role, cancellationToken),
                cancellationToken);
            checks.AddRange(providerChecks);
        }

        return new FullParityReportDto(
            tb.IsBalanced,
            tb.TrialBalanceDifference,
            checks.All(c => c.IsReconciled),
            checks);
    }
}

public sealed class ChartOfAccountsRoleLookup(IUnitOfWork unitOfWork) : IChartOfAccountsRoleLookup
{
    public async Task<IReadOnlySet<string>> GetActiveSystemRolesAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = "SELECT system_role FROM accounting.chart_of_accounts WHERE is_active = TRUE AND system_role IS NOT NULL;";
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            set.Add(reader.GetString(0));
        }

        return set;
    }
}
