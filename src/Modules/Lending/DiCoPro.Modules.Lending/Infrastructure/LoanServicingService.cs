using System.Text.Json;
using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.AuditPrivacy.Contracts;
using DiCoPro.Modules.Lending.Contracts;
using DiCoPro.Modules.Lending.Domain;
using DiCoPro.Modules.PlatformTenancy.Contracts;
using DiCoPro.Modules.PolicyRules.Contracts;
using Npgsql;
using NpgsqlTypes;

namespace DiCoPro.Modules.Lending.Infrastructure;

public sealed class LoanServicingService(
    IUnitOfWork unitOfWork,
    IBusinessClock clock,
    IActorContext actorContext,
    IPlatformTenancyService tenancyService,
    LendingService lendingService,
    IAccountingGlService accountingGl,
    IAuditPrivacyService auditService) : ILendingServicingService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<PastDueInstallmentDto>> GetPastDueMonitorAsync(DateOnly asOfDate, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        // Strictly derived from active non-superseded unpaid installments past due date (immune to status text shifts!)
        cmd.CommandText = """
            SELECT l.id, l.loan_no, l.member_id, i.id, i.installment_no, i.due_date,
                   (@asof - i.due_date) AS days_past_due,
                   (i.principal_due - i.principal_paid) AS unpaid_prin,
                   (i.interest_due - i.interest_paid) AS unpaid_int,
                   (i.penalty_assessed - i.penalty_paid) AS unpaid_pen
            FROM lending.loan_installments i
            INNER JOIN lending.loans l ON l.id = i.loan_id
            WHERE l.status IN ('ACTIVE', 'PAST_DUE', 'RESTRUCTURED', 'UNDER_COLLECTION')
              AND i.is_superseded = FALSE
              AND i.due_date < @asof
              AND ((i.principal_due - i.principal_paid) + (i.interest_due - i.interest_paid) + (i.penalty_assessed - i.penalty_paid)) > 0
            ORDER BY i.due_date ASC, l.loan_no ASC;
            """;
        cmd.Parameters.AddWithValue("asof", asOfDate);

        var rows = new List<PastDueInstallmentDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var dpd = reader.GetInt32(6);
            var up = reader.GetDecimal(7);
            var ui = reader.GetDecimal(8);
            var upen = reader.GetDecimal(9);
            var bucket = dpd switch
            {
                <= 30 => "1-30 DAYS",
                <= 60 => "31-60 DAYS",
                <= 90 => "61-90 DAYS",
                _ => "90+ DAYS"
            };

            rows.Add(new PastDueInstallmentDto(
                reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2),
                reader.GetGuid(3), reader.GetInt32(4), reader.GetFieldValue<DateOnly>(5),
                dpd, bucket, up, ui, upen, up + ui + upen));
        }

        return rows;
    }

    public async Task<IReadOnlyList<PenaltyReviewDto>> GeneratePenaltySuggestionsAsync(DateOnly asOfDate, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.LoanOfficer, CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var billingPeriod = asOfDate.ToString("yyyyMM");

            // Load overdue installments along with frozen contract snapshot, maturity date & total loan remaining balance
            var candidates = new List<(Guid LoanId, Guid InstallmentId, int InstallmentNo, int Dpd, decimal UnpaidBase, DateOnly? Maturity, string SnapshotJson)>();
            await using (var selCmd = unitOfWork.Connection.CreateCommand())
            {
                selCmd.Transaction = unitOfWork.CurrentTransaction;
                selCmd.CommandText = """
                    SELECT l.id, i.id, i.installment_no, (@asof - i.due_date) AS dpd,
                           ((i.principal_due - i.principal_paid) + (i.interest_due - i.interest_paid)) AS unpaid_base,
                           l.maturity_date,
                           l.contract_policy_snapshot_jsonb::text
                    FROM lending.loan_installments i
                    INNER JOIN lending.loans l ON l.id = i.loan_id
                    WHERE l.status IN ('ACTIVE', 'PAST_DUE', 'RESTRUCTURED', 'UNDER_COLLECTION')
                      AND i.is_superseded = FALSE
                      AND i.due_date < @asof
                      AND ((i.principal_due - i.principal_paid) + (i.interest_due - i.interest_paid)) > 0
                      AND NOT EXISTS (
                          SELECT 1 FROM lending.loan_penalty_reviews pr
                          WHERE pr.installment_id = i.id
                            AND pr.status IN ('SUGGESTED', 'APPROVED', 'WAIVED')
                            AND (pr.billing_period_yyyymm = @bper OR (pr.billing_period_yyyymm IS NULL AND pr.status = 'SUGGESTED'))
                      )
                    ORDER BY l.id ASC, i.due_date ASC, i.installment_no ASC;
                    """;
                selCmd.Parameters.AddWithValue("asof", asOfDate);
                selCmd.Parameters.AddWithValue("bper", billingPeriod);
                await using var reader = await selCmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    candidates.Add((
                        reader.GetGuid(0), reader.GetGuid(1), reader.GetInt32(2), reader.GetInt32(3),
                        reader.GetDecimal(4),
                        reader.IsDBNull(5) ? null : reader.GetFieldValue<DateOnly>(5),
                        reader.GetString(6)));
                }
            }

            var created = new List<PenaltyReviewDto>();
            var now = clock.UtcNow;

            foreach (var loanGroup in candidates.GroupBy(c => c.LoanId))
            {
                var first = loanGroup.First();
                var policy = JsonSerializer.Deserialize<LoanProductPolicyPayload>(first.SnapshotJson, JsonOptions)!;
                var isPostMaturity = first.Maturity.HasValue && asOfDate > first.Maturity.Value;

                if (isPostMaturity &&
                    string.Equals(policy.MaturityPenaltyFrequency, MaturityPenaltyFrequencies.OneTime, StringComparison.OrdinalIgnoreCase))
                {
                    await using var oneTimeChk = unitOfWork.Connection.CreateCommand();
                    oneTimeChk.Transaction = unitOfWork.CurrentTransaction;
                    oneTimeChk.CommandText = """
                        SELECT EXISTS (
                            SELECT 1 FROM lending.loan_penalty_reviews
                            WHERE loan_id = @lid
                              AND penalty_basis LIKE 'MATURITY%'
                              AND status IN ('SUGGESTED', 'APPROVED', 'WAIVED')
                        );
                        """;
                    oneTimeChk.Parameters.AddWithValue("lid", first.LoanId);
                    if ((bool)(await oneTimeChk.ExecuteScalarAsync(cancellationToken) ?? false))
                    {
                        continue;
                    }
                }

                if (isPostMaturity &&
                    string.Equals(policy.MaturityPenaltyBase, MaturityPenaltyBases.TotalRemainingBalance, StringComparison.OrdinalIgnoreCase))
                {
                    // Deduplicate total-balance maturity penalties strictly at (loan_id, billing_period_yyyymm) scope
                    await using (var loanPeriodChk = unitOfWork.Connection.CreateCommand())
                    {
                        loanPeriodChk.Transaction = unitOfWork.CurrentTransaction;
                        loanPeriodChk.CommandText = """
                            SELECT EXISTS (
                                SELECT 1 FROM lending.loan_penalty_reviews
                                WHERE loan_id = @lid
                                  AND billing_period_yyyymm = @bper
                                  AND penalty_basis LIKE 'MATURITY_TOTAL_BALANCE%'
                                  AND status IN ('SUGGESTED', 'APPROVED', 'WAIVED')
                            );
                            """;
                        loanPeriodChk.Parameters.AddWithValue("lid", first.LoanId);
                        loanPeriodChk.Parameters.AddWithValue("bper", billingPeriod);
                        if ((bool)(await loanPeriodChk.ExecuteScalarAsync(cancellationToken) ?? false))
                        {
                            continue;
                        }
                    }

                    var qualifying = loanGroup.Where(c => c.Dpd > policy.GracePeriodDays).ToList();
                    if (qualifying.Count == 0) continue;

                    var target = qualifying[^1];
                    decimal totalRemainingLoanBalance;
                    await using (var totCmd = unitOfWork.Connection.CreateCommand())
                    {
                        totCmd.Transaction = unitOfWork.CurrentTransaction;
                        totCmd.CommandText = """
                            SELECT COALESCE(SUM((principal_due - principal_paid) + (interest_due - interest_paid)), 0)
                            FROM lending.loan_installments
                            WHERE loan_id = @lid AND is_superseded = FALSE;
                            """;
                        totCmd.Parameters.AddWithValue("lid", first.LoanId);
                        totalRemainingLoanBalance = Convert.ToDecimal(await totCmd.ExecuteScalarAsync(cancellationToken));
                    }

                    var suggested = Money.Php(totalRemainingLoanBalance).MultiplyByRate(policy.MaturityDefaultPenaltyRate).Amount;
                    if (suggested <= 0m) continue;

                    created.Add(await InsertPenaltySuggestionInActiveTxAsync(
                        first.LoanId, target.InstallmentId, asOfDate, billingPeriod,
                        $"MATURITY_TOTAL_BALANCE_{policy.MaturityPenaltyFrequency}", target.Dpd, suggested, actor.UserId, now, cancellationToken));
                    continue;
                }

                foreach (var c in loanGroup)
                {
                    if (c.Dpd <= policy.GracePeriodDays) continue;

                    var rate = isPostMaturity ? policy.MaturityDefaultPenaltyRate : policy.MonthlyPenaltyRate;
                    var basis = isPostMaturity
                        ? $"MATURITY_INSTALLMENT_{policy.MaturityPenaltyFrequency}"
                        : "MONTHLY_INSTALLMENT";
                    var suggested = Money.Php(c.UnpaidBase).MultiplyByRate(rate).Amount;
                    if (suggested <= 0m) continue;

                    created.Add(await InsertPenaltySuggestionInActiveTxAsync(
                        c.LoanId, c.InstallmentId, asOfDate, billingPeriod, basis, c.Dpd, suggested, actor.UserId, now, cancellationToken));
                }
            }

            if (created.Count > 0)
            {
                await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                    "Lending",
                    "GeneratePenaltySuggestions",
                    "PenaltyReviewBatch",
                    asOfDate.ToString("yyyy-MM-dd"),
                    $"Generated {created.Count} suggested penalty review items as of {asOfDate:yyyy-MM-dd} (period {billingPeriod}; zero silent auto-posting)."), cancellationToken);
            }

            await unitOfWork.CommitAsync(cancellationToken);
            return created;
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    private async Task<PenaltyReviewDto> InsertPenaltySuggestionInActiveTxAsync(
        Guid loanId,
        Guid installmentId,
        DateOnly asOfDate,
        string billingPeriod,
        string penaltyBasis,
        int dpd,
        decimal suggested,
        Guid preparedByUserId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        await using var insCmd = unitOfWork.Connection.CreateCommand();
        insCmd.Transaction = unitOfWork.CurrentTransaction;
        insCmd.CommandText = """
            INSERT INTO lending.loan_penalty_reviews
                (id, loan_id, installment_id, as_of_date, billing_period_yyyymm, penalty_basis, days_past_due, suggested_amount,
                 approved_amount, status, reason, prepared_by_user_id, approved_by_user_id, created_at_utc, decided_at_utc)
            VALUES
                (@id, @lid, @iid, @asof, @bper, @pbasis, @dpd, @sug,
                 NULL, 'SUGGESTED', NULL, @prep, NULL, @now, NULL);
            """;
        insCmd.Parameters.AddWithValue("id", id);
        insCmd.Parameters.AddWithValue("lid", loanId);
        insCmd.Parameters.AddWithValue("iid", installmentId);
        insCmd.Parameters.AddWithValue("asof", asOfDate);
        insCmd.Parameters.AddWithValue("bper", billingPeriod);
        insCmd.Parameters.AddWithValue("pbasis", penaltyBasis);
        insCmd.Parameters.AddWithValue("dpd", dpd);
        insCmd.Parameters.AddWithValue("sug", suggested);
        insCmd.Parameters.AddWithValue("prep", preparedByUserId);
        insCmd.Parameters.AddWithValue("now", now);
        await insCmd.ExecuteNonQueryAsync(cancellationToken);

        return new PenaltyReviewDto(
            id, loanId, installmentId, asOfDate, dpd, suggested, null,
            "SUGGESTED", null, preparedByUserId, null, now, null);
    }

    public async Task<IReadOnlyList<PenaltyReviewDto>> ListPenaltyReviewsAsync(string? status, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, loan_id, installment_id, as_of_date, days_past_due, suggested_amount,
                   approved_amount, status, reason, prepared_by_user_id, approved_by_user_id,
                   created_at_utc, decided_at_utc
            FROM lending.loan_penalty_reviews
            WHERE (@st IS NULL OR status = @st)
            ORDER BY created_at_utc DESC
            LIMIT 200;
            """;
        var st = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();
        cmd.Parameters.Add(new NpgsqlParameter("st", NpgsqlDbType.Text) { Value = (object?)st ?? DBNull.Value });

        var list = new List<PenaltyReviewDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(ReadPenaltyReview(reader));
        }

        return list;
    }

    public async Task<PenaltyReviewDto> DecidePenaltyReviewAsync(
        Guid reviewId,
        string decision,
        decimal? approvedAmount,
        string reason,
        CancellationToken cancellationToken)
    {
        var dec = (decision ?? string.Empty).Trim().ToUpperInvariant();
        if (dec is not ("APPROVED" or "WAIVED" or "REJECTED"))
        {
            throw new DomainRuleException("INVALID_PENALTY_DECISION", "Decision must be APPROVED, WAIVED, or REJECTED.");
        }

        var approver = dec == "WAIVED"
            ? actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin)
            : actorContext.RequireRole(CooperativeRoles.LoanOfficer, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new DomainRuleException("DECISION_REASON_REQUIRED", "A written reason is required for penalty review decisions.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            PenaltyReviewDto review;
            await using (var selCmd = unitOfWork.Connection.CreateCommand())
            {
                selCmd.Transaction = unitOfWork.CurrentTransaction;
                selCmd.CommandText = """
                    SELECT id, loan_id, installment_id, as_of_date, days_past_due, suggested_amount,
                           approved_amount, status, reason, prepared_by_user_id, approved_by_user_id,
                           created_at_utc, decided_at_utc
                    FROM lending.loan_penalty_reviews
                    WHERE id = @id
                    FOR UPDATE;
                    """;
                selCmd.Parameters.AddWithValue("id", reviewId);
                await using var reader = await selCmd.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                {
                    throw new NotFoundDomainException($"Penalty review '{reviewId}' was not found.");
                }

                review = ReadPenaltyReview(reader);
            }

            if (review.Status != "SUGGESTED")
            {
                throw new DomainRuleException("PENALTY_ALREADY_DECIDED", $"Penalty review is already '{review.Status}'.");
            }

            // Block penalty decision if target installment was superseded or parent loan is closed
            await using (var chkInst = unitOfWork.Connection.CreateCommand())
            {
                chkInst.Transaction = unitOfWork.CurrentTransaction;
                chkInst.CommandText = """
                    SELECT i.is_superseded, l.status
                    FROM lending.loan_installments i
                    INNER JOIN lending.loans l ON l.id = i.loan_id
                    WHERE i.id = @iid;
                    """;
                chkInst.Parameters.AddWithValue("iid", review.InstallmentId);
                await using var r = await chkInst.ExecuteReaderAsync(cancellationToken);
                if (!await r.ReadAsync(cancellationToken) || r.GetBoolean(0) || r.GetString(1) is LoanStatuses.PaidOff or LoanStatuses.Rejected)
                {
                    throw new DomainRuleException(
                        "INSTALLMENT_SUPERSEDED_OR_CLOSED",
                        "Cannot decide penalty review on a superseded installment or closed loan.");
                }
            }

            var smallBranchOverride = await tenancyService.IsSmallBranchOverrideEnabledAsync(cancellationToken);
            if (dec == "WAIVED" && review.PreparedByUserId == approver.UserId && !smallBranchOverride)
            {
                throw new ForbiddenOperationException("Maker-checker violation: penalty waivers require a second distinct approver.");
            }

            var finalAmount = dec == "APPROVED"
                ? Money.Php(approvedAmount ?? review.SuggestedAmount).Amount
                : 0m;
            if (dec == "APPROVED" && finalAmount <= 0m)
            {
                throw new DomainRuleException("INVALID_APPROVED_PENALTY", "Approved penalty amount must be positive.");
            }

            var now = clock.UtcNow;
            await using (var updRev = unitOfWork.Connection.CreateCommand())
            {
                updRev.Transaction = unitOfWork.CurrentTransaction;
                updRev.CommandText = """
                    UPDATE lending.loan_penalty_reviews
                    SET status = @st, approved_amount = @amt, reason = @reason, approved_by_user_id = @appr, decided_at_utc = @now
                    WHERE id = @id;
                    """;
                updRev.Parameters.AddWithValue("st", dec);
                updRev.Parameters.AddWithValue("amt", finalAmount);
                updRev.Parameters.AddWithValue("reason", reason.Trim());
                updRev.Parameters.AddWithValue("appr", approver.UserId);
                updRev.Parameters.AddWithValue("now", now);
                updRev.Parameters.AddWithValue("id", reviewId);
                await updRev.ExecuteNonQueryAsync(cancellationToken);
            }

            if (dec == "APPROVED")
            {
                await using var updInst = unitOfWork.Connection.CreateCommand();
                updInst.Transaction = unitOfWork.CurrentTransaction;
                updInst.CommandText = "UPDATE lending.loan_installments SET penalty_assessed = penalty_assessed + @amt WHERE id = @iid;";
                updInst.Parameters.AddWithValue("amt", finalAmount);
                updInst.Parameters.AddWithValue("iid", review.InstallmentId);
                await updInst.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Lending",
                $"PenaltyReview_{dec}",
                "PenaltyReview",
                reviewId.ToString(),
                $"Penalty review {dec} (Suggested: {review.SuggestedAmount:N2}, Final: {finalAmount:N2}) — {reason.Trim()}",
                OverrideUsed: dec == "WAIVED" && review.PreparedByUserId == approver.UserId && smallBranchOverride), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return review with
            {
                Status = dec,
                ApprovedAmount = finalAmount,
                Reason = reason.Trim(),
                ApprovedByUserId = approver.UserId,
                DecidedAtUtc = now
            };
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<LoanRestructureDto> RestructureLoanAsync(RestructureLoanCommand command, CancellationToken cancellationToken)
    {
        var approver = actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        if (string.IsNullOrWhiteSpace(command.BoardResolutionRef))
        {
            throw new DomainRuleException("BOARD_RESOLUTION_REQUIRED", "Loan restructure requires a Board Resolution Reference.");
        }

        if (string.IsNullOrWhiteSpace(command.Reason))
        {
            throw new DomainRuleException("RESTRUCTURE_REASON_REQUIRED", "Loan restructure reason is required.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var (loan, snapshotJson, preparedBy) = await lendingService.LockLoanForUpdateAsync(command.LoanId, cancellationToken);
            if (loan.Status is not (LoanStatuses.Active or LoanStatuses.PastDue or LoanStatuses.Restructured or LoanStatuses.UnderCollection))
            {
                throw new DomainRuleException("LOAN_NOT_RESTRUCTURABLE", $"Loan '{loan.LoanNo}' in status '{loan.Status}' cannot be restructured.");
            }

            if (loan.RemainingPrincipal <= 0m)
            {
                throw new DomainRuleException("ZERO_BALANCE_RESTRUCTURE", "Cannot restructure a loan with zero remaining principal.");
            }

            var frozenPolicy = JsonSerializer.Deserialize<LoanProductPolicyPayload>(snapshotJson, JsonOptions)!;
            if (loan.RestructureCount >= frozenPolicy.MaxRestructures)
            {
                throw new DomainRuleException(
                    "MAX_RESTRUCTURES_EXCEEDED",
                    $"Loan '{loan.LoanNo}' has reached maximum allowed restructures ({frozenPolicy.MaxRestructures}).");
            }

            // Enforce maker-checker separation on loan restructures unless onboarding small-branch override is enabled
            var smallBranchOverride = await tenancyService.IsSmallBranchOverrideEnabledAsync(cancellationToken);
            if (preparedBy == approver.UserId && !smallBranchOverride)
            {
                throw new ForbiddenOperationException("Maker-checker violation: loan restructure must be approved by a distinct Branch Head / System Admin.");
            }

            // Board-configurable restructure arrears handling (CASH_FIRST_ONLY | DUAL_WAIVER | CAPITALIZE)
            var arrearsMode = string.IsNullOrWhiteSpace(command.ArrearsMode)
                ? RestructureArrearsModes.CashFirstOnly
                : command.ArrearsMode.Trim().ToUpperInvariant();
            if (arrearsMode is not (RestructureArrearsModes.CashFirstOnly or RestructureArrearsModes.DualWaiver or RestructureArrearsModes.Capitalize))
            {
                throw new DomainRuleException("INVALID_ARREARS_MODE", $"Unsupported restructure arrears mode '{arrearsMode}'.");
            }

            decimal unpaidPenalties, overdueInterest;
            await using (var arrearsCmd = unitOfWork.Connection.CreateCommand())
            {
                arrearsCmd.Transaction = unitOfWork.CurrentTransaction;
                arrearsCmd.CommandText = """
                    SELECT COALESCE(SUM(penalty_assessed - penalty_paid), 0),
                           COALESCE(SUM(CASE WHEN due_date < @rdate THEN (interest_due - interest_paid) ELSE 0 END), 0)
                    FROM lending.loan_installments
                    WHERE loan_id = @lid AND is_superseded = FALSE;
                    """;
                arrearsCmd.Parameters.AddWithValue("lid", loan.Id);
                arrearsCmd.Parameters.AddWithValue("rdate", command.RestructureDate);
                await using var ar = await arrearsCmd.ExecuteReaderAsync(cancellationToken);
                await ar.ReadAsync(cancellationToken);
                unpaidPenalties = ar.GetDecimal(0);
                overdueInterest = ar.GetDecimal(1);
            }

            var allowedModes = frozenPolicy.AllowedRestructureArrearsModes is { Count: > 0 }
                ? frozenPolicy.AllowedRestructureArrearsModes
                : [RestructureArrearsModes.DualWaiver, RestructureArrearsModes.Capitalize];

            decimal waivedInterest = 0m, waivedPenalty = 0m, capitalizedInterest = 0m, capitalizedPenalty = 0m;
            var newPrincipalBalance = loan.RemainingPrincipal;
            Guid? capitalizationJvId = null;

            if (unpaidPenalties > 0m || overdueInterest > 0m)
            {
                if (arrearsMode == RestructureArrearsModes.CashFirstOnly)
                {
                    throw new DomainRuleException(
                        "UNSETTLED_ARREARS_BEFORE_RESTRUCTURE",
                        $"Cannot restructure '{loan.LoanNo}' while unpaid approved penalties ({unpaidPenalties:N2}) or overdue accrued interest ({overdueInterest:N2}) remain unsettled. Collect cash first or select Board-approved DUAL_WAIVER / CAPITALIZE mode.");
                }

                if (!allowedModes.Contains(arrearsMode, StringComparer.OrdinalIgnoreCase))
                {
                    throw new DomainRuleException(
                        "RESTRUCTURE_ARREARS_MODE_DISALLOWED",
                        $"Policy for '{loan.ProductCode}' does not permit restructure arrears mode '{arrearsMode}'. Allowed: {string.Join(", ", allowedModes)}.");
                }

                if (arrearsMode == RestructureArrearsModes.DualWaiver)
                {
                    waivedInterest = overdueInterest;
                    waivedPenalty = unpaidPenalties;
                }
                else if (arrearsMode == RestructureArrearsModes.Capitalize)
                {
                    capitalizedInterest = overdueInterest;
                    capitalizedPenalty = unpaidPenalties;
                    var capitalizedTotal = capitalizedInterest + capitalizedPenalty;
                    newPrincipalBalance = loan.RemainingPrincipal + capitalizedTotal;

                    var capLines = new List<JournalLineInput>
                    {
                        new(null, SystemAccountRoles.LoansReceivable, capitalizedTotal, 0m, MemberId: loan.MemberId, LoanId: loan.Id, Memo: $"Capitalize arrears on restructure {loan.LoanNo}")
                    };
                    if (capitalizedInterest > 0m)
                    {
                        capLines.Add(new(null, SystemAccountRoles.InterestIncomeLoans, 0m, capitalizedInterest, MemberId: loan.MemberId, LoanId: loan.Id, Memo: $"Capitalized overdue interest {loan.LoanNo}"));
                    }
                    if (capitalizedPenalty > 0m)
                    {
                        capLines.Add(new(null, SystemAccountRoles.PenaltyIncome, 0m, capitalizedPenalty, MemberId: loan.MemberId, LoanId: loan.Id, Memo: $"Capitalized approved penalties {loan.LoanNo}"));
                    }

                    var capJv = await accountingGl.PostOperationalEntryInActiveTxAsync(new PostJournalCommand(
                        command.RestructureDate,
                        $"Loan restructure arrears capitalization {loan.LoanNo} (BR {command.BoardResolutionRef.Trim()}): Int {capitalizedInterest:N2}, Pen {capitalizedPenalty:N2}",
                        "Lending",
                        "LoanRestructureCapitalization",
                        $"REST-CAP-{loan.Id}-{loan.RestructureCount + 1}",
                        capLines,
                        ForcePosted: true), cancellationToken);
                    capitalizationJvId = capJv.Id;
                }
            }

            // Find current active schedule version
            Guid currentVersionId;
            int currentVersionNo;
            await using (var verCmd = unitOfWork.Connection.CreateCommand())
            {
                verCmd.Transaction = unitOfWork.CurrentTransaction;
                verCmd.CommandText = """
                    SELECT id, version_no
                    FROM lending.loan_schedule_versions
                    WHERE loan_id = @lid
                    ORDER BY version_no DESC
                    LIMIT 1;
                    """;
                verCmd.Parameters.AddWithValue("lid", loan.Id);
                await using var vr = await verCmd.ExecuteReaderAsync(cancellationToken);
                if (!await vr.ReadAsync(cancellationToken))
                {
                    throw new DomainRuleException("NO_ACTIVE_SCHEDULE", "Loan has no active schedule version to supersede.");
                }

                currentVersionId = vr.GetGuid(0);
                currentVersionNo = vr.GetInt32(1);
            }

            // Mark all prior non-superseded installments as superseded cleanly (preserving full audit trail!)
            await using (var supCmd = unitOfWork.Connection.CreateCommand())
            {
                supCmd.Transaction = unitOfWork.CurrentTransaction;
                supCmd.CommandText = """
                    UPDATE lending.loan_installments
                    SET is_superseded = TRUE
                    WHERE loan_id = @lid AND is_superseded = FALSE;
                    """;
                supCmd.Parameters.AddWithValue("lid", loan.Id);
                await supCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            // Auto-cancel any pending SUGGESTED penalty reviews belonging to superseded installments
            await using (var cancelPenCmd = unitOfWork.Connection.CreateCommand())
            {
                cancelPenCmd.Transaction = unitOfWork.CurrentTransaction;
                cancelPenCmd.CommandText = """
                    UPDATE lending.loan_penalty_reviews
                    SET status = 'REJECTED',
                        approved_amount = 0,
                        reason = 'Auto-cancelled upon loan restructure',
                        approved_by_user_id = @appr,
                        decided_at_utc = @now
                    WHERE loan_id = @lid AND status = 'SUGGESTED';
                    """;
                cancelPenCmd.Parameters.AddWithValue("appr", approver.UserId);
                cancelPenCmd.Parameters.AddWithValue("now", clock.UtcNow);
                cancelPenCmd.Parameters.AddWithValue("lid", loan.Id);
                await cancelPenCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            // Generate new schedule on the new restructured principal balance
            var newTerm = command.NewTermMonths ?? frozenPolicy.RestructureTermMonths;
            var newRate = command.NewMonthlyInterestRate ?? frozenPolicy.RestructureMonthlyInterestRate;
            var newMethod = string.IsNullOrWhiteSpace(command.InterestMethod)
                ? frozenPolicy.InterestMethod
                : command.InterestMethod.Trim().ToUpperInvariant();

            var newSchedule = LoanCalculationEngine.GenerateSchedule(
                newPrincipalBalance, newRate, newTerm, newMethod, command.RestructureDate);

            var newVersionId = await lendingService.InsertScheduleVersionAsync(
                loan.Id, currentVersionNo + 1, "RESTRUCTURE", newMethod, newRate, newTerm,
                newPrincipalBalance, newSchedule, cancellationToken);

            var nextRestructureNo = loan.RestructureCount + 1;
            var restructureId = Guid.NewGuid();
            var now = clock.UtcNow;

            await using (var insRest = unitOfWork.Connection.CreateCommand())
            {
                insRest.Transaction = unitOfWork.CurrentTransaction;
                insRest.CommandText = """
                    INSERT INTO lending.loan_restructures
                        (id, loan_id, restructure_no, restructure_date, balance_before, new_principal_balance,
                         new_term_months, new_monthly_interest_rate, interest_method, board_resolution_ref, reason,
                         arrears_mode, waived_interest, waived_penalty, capitalized_interest, capitalized_penalty, journal_entry_id,
                         supersedes_schedule_version_id, new_schedule_version_id, prepared_by_user_id, approved_by_user_id, created_at_utc)
                    VALUES
                        (@id, @lid, @rno, @rdate, @bbef, @bnew,
                         @term, @rate, @imeth, @bref, @reason,
                         @amode, @wint, @wpen, @cint, @cpen, @jeid,
                         @supv, @newv, @prep, @appr, @now);
                    """;
                insRest.Parameters.AddWithValue("id", restructureId);
                insRest.Parameters.AddWithValue("lid", loan.Id);
                insRest.Parameters.AddWithValue("rno", nextRestructureNo);
                insRest.Parameters.AddWithValue("rdate", command.RestructureDate);
                insRest.Parameters.AddWithValue("bbef", loan.RemainingPrincipal);
                insRest.Parameters.AddWithValue("bnew", newPrincipalBalance);
                insRest.Parameters.AddWithValue("term", newTerm);
                insRest.Parameters.AddWithValue("rate", newRate);
                insRest.Parameters.AddWithValue("imeth", newMethod);
                insRest.Parameters.AddWithValue("bref", command.BoardResolutionRef.Trim());
                insRest.Parameters.AddWithValue("reason", command.Reason.Trim());
                insRest.Parameters.AddWithValue("amode", arrearsMode);
                insRest.Parameters.AddWithValue("wint", waivedInterest);
                insRest.Parameters.AddWithValue("wpen", waivedPenalty);
                insRest.Parameters.AddWithValue("cint", capitalizedInterest);
                insRest.Parameters.AddWithValue("cpen", capitalizedPenalty);
                insRest.Parameters.AddWithValue("jeid", (object?)capitalizationJvId ?? DBNull.Value);
                insRest.Parameters.AddWithValue("supv", currentVersionId);
                insRest.Parameters.AddWithValue("newv", newVersionId);
                insRest.Parameters.AddWithValue("prep", preparedBy);
                insRest.Parameters.AddWithValue("appr", approver.UserId);
                insRest.Parameters.AddWithValue("now", now);
                await insRest.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var updLoan = unitOfWork.Connection.CreateCommand())
            {
                updLoan.Transaction = unitOfWork.CurrentTransaction;
                updLoan.CommandText = """
                    UPDATE lending.loans
                    SET status = 'RESTRUCTURED',
                        remaining_principal = @bnew,
                        restructure_count = @rcnt,
                        maturity_date = @mdate,
                        monthly_interest_rate = @rate,
                        interest_method = @imeth,
                        updated_at_utc = @now
                    WHERE id = @lid;
                    """;
                updLoan.Parameters.AddWithValue("bnew", newPrincipalBalance);
                updLoan.Parameters.AddWithValue("rcnt", nextRestructureNo);
                updLoan.Parameters.AddWithValue("mdate", newSchedule[^1].DueDate);
                updLoan.Parameters.AddWithValue("rate", newRate);
                updLoan.Parameters.AddWithValue("imeth", newMethod);
                updLoan.Parameters.AddWithValue("now", now);
                updLoan.Parameters.AddWithValue("lid", loan.Id);
                await updLoan.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Lending",
                "RestructureLoan",
                "LoanRestructure",
                restructureId.ToString(),
                $"Restructured {loan.LoanNo} (#{nextRestructureNo}, {arrearsMode}): Balance {loan.RemainingPrincipal:N2} -> {newPrincipalBalance:N2} over {newTerm}m @ {newRate:P2}/mo ({newMethod}). Waived Int/Pen: {waivedInterest:N2}/{waivedPenalty:N2}; Capitalized Int/Pen: {capitalizedInterest:N2}/{capitalizedPenalty:N2}.",
                ReferenceNo: loan.LoanNo,
                BoardResolutionRef: command.BoardResolutionRef.Trim()), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return new LoanRestructureDto(
                restructureId, loan.Id, nextRestructureNo, command.RestructureDate,
                loan.RemainingPrincipal, newPrincipalBalance, newTerm, newRate, newMethod,
                command.BoardResolutionRef.Trim(), command.Reason.Trim(), currentVersionId, newVersionId, now,
                arrearsMode, waivedInterest, waivedPenalty, capitalizedInterest, capitalizedPenalty, capitalizationJvId);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<IReadOnlyList<LoanRestructureDto>> ListLoanRestructuresAsync(Guid loanId, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, loan_id, restructure_no, restructure_date, balance_before, new_principal_balance,
                   new_term_months, new_monthly_interest_rate, interest_method, board_resolution_ref, reason,
                   supersedes_schedule_version_id, new_schedule_version_id, created_at_utc,
                   arrears_mode, waived_interest, waived_penalty, capitalized_interest, capitalized_penalty, journal_entry_id
            FROM lending.loan_restructures
            WHERE loan_id = @lid
            ORDER BY restructure_no DESC;
            """;
        cmd.Parameters.AddWithValue("lid", loanId);

        var list = new List<LoanRestructureDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new LoanRestructureDto(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetInt32(2),
                reader.GetFieldValue<DateOnly>(3), reader.GetDecimal(4), reader.GetDecimal(5),
                reader.GetInt32(6), reader.GetDecimal(7), reader.GetString(8),
                reader.GetString(9), reader.GetString(10), reader.GetGuid(11),
                reader.GetGuid(12), reader.GetFieldValue<DateTimeOffset>(13),
                reader.GetString(14), reader.GetDecimal(15), reader.GetDecimal(16),
                reader.GetDecimal(17), reader.GetDecimal(18),
                reader.IsDBNull(19) ? null : reader.GetGuid(19)));
        }

        return list;
    }

    private static PenaltyReviewDto ReadPenaltyReview(NpgsqlDataReader reader) =>
        new(
            reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2),
            reader.GetFieldValue<DateOnly>(3), reader.GetInt32(4), reader.GetDecimal(5),
            reader.IsDBNull(6) ? null : reader.GetDecimal(6),
            reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.GetGuid(9),
            reader.IsDBNull(10) ? null : reader.GetGuid(10),
            reader.GetFieldValue<DateTimeOffset>(11),
            reader.IsDBNull(12) ? null : reader.GetFieldValue<DateTimeOffset>(12));
}
