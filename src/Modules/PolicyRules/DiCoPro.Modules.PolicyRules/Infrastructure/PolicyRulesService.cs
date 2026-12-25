using System.Text.Json;
using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AuditPrivacy.Contracts;
using DiCoPro.Modules.PlatformTenancy.Contracts;
using DiCoPro.Modules.PolicyRules.Contracts;
using DiCoPro.Modules.PolicyRules.Domain;
using Npgsql;
using NpgsqlTypes;

namespace DiCoPro.Modules.PolicyRules.Infrastructure;

public sealed class PolicyRulesService(
    IUnitOfWork unitOfWork,
    IBusinessClock clock,
    IActorContext actorContext,
    IPlatformTenancyService tenancyService,
    IChartOfAccountsRoleLookup coaRoleLookup,
    IAuditPrivacyService auditService) : IPolicyRulesService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<PolicyVersionDto>> SeedDiCoProBaselineAsync(
        string boardResolutionRef,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        if (string.IsNullOrWhiteSpace(boardResolutionRef))
        {
            throw new DomainRuleException("BOARD_RESOLUTION_REQUIRED", "Initial policy baseline requires a Board Resolution Reference.");
        }

        var currentOffice = await tenancyService.GetOfficeProfileAsync(cancellationToken);
        if (currentOffice.OnboardingState is not (OnboardingStates.Step1OfficeProfile or OnboardingStates.Step2Modules or OnboardingStates.Step3PolicySeed or OnboardingStates.Step4CoaPosting))
        {
            throw new DomainRuleException(
                "BASELINE_SEED_LOCKED",
                $"SeedDiCoProBaseline is only permitted during initial onboarding (current state: '{currentOffice.OnboardingState}').");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var effectiveFrom = new DateOnly(clock.BusinessDate.Year, 1, 1);
            var created = new List<PolicyVersionDto>();

            var regularLoan = new LoanProductPolicyPayload(
                ProductCode: "REGULAR_LOAN",
                ProductName: "DiCoPro Standard Member Loan",
                InterestMethod: InterestMethods.FlatAddOn,
                MonthlyInterestRate: 0.02m,
                StandardTermMonths: 6,
                ServiceChargeRate: 0.03m,
                SavingsRetentionRate: 0.005m,
                CbuRetentionRate: 0.00m,
                MonthlyPenaltyRate: 0.01m,
                MaturityDefaultPenaltyRate: 0.03m,
                RestructureMonthlyInterestRate: 0.02m,
                RestructureTermMonths: 3,
                MaxRestructures: 2,
                PaymentAllocationOrder: ["Penalty", "Interest", "Principal", "Other"],
                GracePeriodDays: 0,
                MaturityPenaltyBase: MaturityPenaltyBases.PerOverdueInstallment,
                MaturityPenaltyFrequency: MaturityPenaltyFrequencies.Monthly,
                EarlyPayoffMode: EarlyPayoffModes.FullScheduledInterest,
                MaxConcurrentActiveLoans: 1,
                MaxLoanToCbuMultiple: 0m,
                UnderwritingGateMode: UnderwritingGateModes.Warn,
                SavingsRetentionHoldMode: SavingsRetentionHoldModes.WithdrawableAnytime,
                AllowedRestructureArrearsModes: [RestructureArrearsModes.DualWaiver, RestructureArrearsModes.Capitalize]);

            var diminishingLoan = new LoanProductPolicyPayload(
                ProductCode: "DIMINISHING_LOAN",
                ProductName: "Diminishing Balance Member Loan",
                InterestMethod: InterestMethods.DiminishingBalance,
                MonthlyInterestRate: 0.015m,
                StandardTermMonths: 12,
                ServiceChargeRate: 0.02m,
                SavingsRetentionRate: 0.005m,
                CbuRetentionRate: 0.01m,
                MonthlyPenaltyRate: 0.01m,
                MaturityDefaultPenaltyRate: 0.03m,
                RestructureMonthlyInterestRate: 0.015m,
                RestructureTermMonths: 6,
                MaxRestructures: 2,
                PaymentAllocationOrder: ["Penalty", "Interest", "Principal", "Other"],
                GracePeriodDays: 0,
                MaturityPenaltyBase: MaturityPenaltyBases.PerOverdueInstallment,
                MaturityPenaltyFrequency: MaturityPenaltyFrequencies.Monthly,
                EarlyPayoffMode: EarlyPayoffModes.ProratedUnearnedRebate,
                MaxConcurrentActiveLoans: 1,
                MaxLoanToCbuMultiple: 0m,
                UnderwritingGateMode: UnderwritingGateModes.Warn,
                SavingsRetentionHoldMode: SavingsRetentionHoldModes.WithdrawableAnytime,
                AllowedRestructureArrearsModes: [RestructureArrearsModes.DualWaiver, RestructureArrearsModes.Capitalize]);

            var toggles = new OperatingTogglesPayload(
                StageOperationalJournalsAsDraft: false,
                IncludeLoanInterestInPatronage: true,
                RequireManualPenaltyReview: true);

            var approval = new ApprovalMatrixPayload(
                HighValueDisbursementThreshold: 25_000m,
                HighValueLoanThreshold: 50_000m,
                RequireMakerCheckerOnWithdrawals: true);

            var migs = new MigsPolicyPayload(
                MinimumPaidUpCbu: 1_200m,
                MaxAllowedPastDueDays: 30,
                MinimumSeminarsPerYear: 1,
                RequireActiveMembership: true);

            var controlledLists = new Dictionary<string, string[]>
            {
                ["membershipTypes"] = ["Regular", "Associate"],
                ["membershipStatuses"] = ["Active", "Inactive", "Withdrawn", "Deceased", "Suspended"],
                ["productsAndServices"] = ["Coco Peat", "Coco Coir", "Bukid Rice", "Trucking Services", "Lending Services", "Other"],
                ["trainingCategories"] = ["Cooperative Governance", "Financial Literacy", "Agriculture", "Coconut Processing", "Entrepreneurship", "Other"],
                ["paymentMethods"] = ["Cash", "Bank Transfer", "E-wallet", "Payroll Deduction", "Check", "Other"]
            };

            created.Add(await InsertInitialBaselinePolicyAsync(PolicyDomains.LoanProduct, "REGULAR_LOAN", regularLoan, effectiveFrom, boardResolutionRef, actor.UserId, cancellationToken));
            created.Add(await InsertInitialBaselinePolicyAsync(PolicyDomains.LoanProduct, "DIMINISHING_LOAN", diminishingLoan, effectiveFrom, boardResolutionRef, actor.UserId, cancellationToken));
            created.Add(await InsertInitialBaselinePolicyAsync(PolicyDomains.OperatingToggles, "DEFAULT", toggles, effectiveFrom, boardResolutionRef, actor.UserId, cancellationToken));
            created.Add(await InsertInitialBaselinePolicyAsync(PolicyDomains.ApprovalMatrix, "DEFAULT", approval, effectiveFrom, boardResolutionRef, actor.UserId, cancellationToken));
            created.Add(await InsertInitialBaselinePolicyAsync(PolicyDomains.MigsRule, "DEFAULT", migs, effectiveFrom, boardResolutionRef, actor.UserId, cancellationToken));
            created.Add(await InsertInitialBaselinePolicyAsync(PolicyDomains.ControlledList, "DEFAULT", controlledLists, effectiveFrom, boardResolutionRef, actor.UserId, cancellationToken));

            var office = await tenancyService.GetOfficeProfileAsync(cancellationToken);
            if (office.OnboardingState is OnboardingStates.Step1OfficeProfile or OnboardingStates.Step2Modules or OnboardingStates.Step3PolicySeed)
            {
                await tenancyService.AdvanceOnboardingStateAsync(OnboardingStates.Step4CoaPosting, null, cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "PolicyRules",
                "SeedDiCoProBaseline",
                "PolicySet",
                "DICOPRO_BASELINE",
                $"Seeded {created.Count} DiCoPro MPC baseline policy versions under Board Resolution '{boardResolutionRef}'.",
                BoardResolutionRef: boardResolutionRef,
                OverrideUsed: true), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return created;
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<(PolicyVersionDto Draft, PolicyDryRunPreviewDto DryRun)> CreateDraftPolicyAsync(
        string policyDomain,
        string policyKey,
        DateOnly effectiveFrom,
        string? boardResolutionRef,
        string payloadJson,
        Guid? rollbackFromVersionId,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        var tier = PolicyDryRunSimulator.ResolveTier(policyDomain);
        var activeCoaRoles = await coaRoleLookup.GetActiveSystemRolesAsync(cancellationToken);
        var dryRun = PolicyDryRunSimulator.Simulate(policyDomain, payloadJson, activeCoaRoles);
        if (!dryRun.IsValid)
        {
            throw new DomainRuleException("POLICY_DRY_RUN_FAILED", string.Join(" ", dryRun.Errors));
        }

        if (tier == PolicyTiers.Tier2Financial && string.IsNullOrWhiteSpace(boardResolutionRef))
        {
            throw new DomainRuleException("BOARD_RESOLUTION_REQUIRED", "Tier 2 financial policy versions require a Board Resolution Reference.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var nextVersion = await GetNextVersionNumberAsync(policyDomain, policyKey, cancellationToken);
            var id = Guid.NewGuid();
            var now = clock.UtcNow;

            var initialStatus = tier == PolicyTiers.Tier1Operational ? "ACTIVE" : "PENDING_APPROVAL";
            Guid? approvedBy = tier == PolicyTiers.Tier1Operational ? actor.UserId : null;
            var smallBranchOverride = false;

            // Unilateral small-branch Tier 2 override is restricted strictly to BranchHead / SystemAdmin (never Bookkeeper)
            if (tier == PolicyTiers.Tier2Financial &&
                actor.IsInRole(CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin) &&
                await tenancyService.IsSmallBranchOverrideEnabledAsync(cancellationToken))
            {
                initialStatus = "ACTIVE";
                approvedBy = actor.UserId;
                smallBranchOverride = true;
            }

            if (initialStatus == "ACTIVE" && effectiveFrom <= clock.BusinessDate)
            {
                await SupersedePreviousActiveUpToDateAsync(policyDomain, policyKey, effectiveFrom, cancellationToken);
            }

            await using var cmd = unitOfWork.Connection.CreateCommand();
            cmd.Transaction = unitOfWork.CurrentTransaction;
            cmd.CommandText = """
                INSERT INTO policy.policy_versions
                    (id, policy_domain, policy_key, tier, version_no, effective_from, status, board_resolution_ref,
                     prepared_by_user_id, approved_by_user_id, small_branch_override_used, dry_run_passed_at_utc,
                     rollback_from_version_id, payload_jsonb, created_at_utc)
                VALUES
                    (@id, @dom, @key, @tier, @ver, @eff, @status, @br,
                     @prep, @appr, @sbo, @dry, @rb, @payload, @now);
                """;
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("dom", policyDomain);
            cmd.Parameters.AddWithValue("key", policyKey.Trim().ToUpperInvariant());
            cmd.Parameters.AddWithValue("tier", tier);
            cmd.Parameters.AddWithValue("ver", nextVersion);
            cmd.Parameters.AddWithValue("eff", effectiveFrom);
            cmd.Parameters.AddWithValue("status", initialStatus);
            cmd.Parameters.AddWithValue("br", (object?)boardResolutionRef?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("prep", actor.UserId);
            cmd.Parameters.AddWithValue("appr", (object?)approvedBy ?? DBNull.Value);
            cmd.Parameters.AddWithValue("sbo", smallBranchOverride);
            cmd.Parameters.AddWithValue("dry", now);
            cmd.Parameters.AddWithValue("rb", (object?)rollbackFromVersionId ?? DBNull.Value);
            cmd.Parameters.Add(new NpgsqlParameter("payload", NpgsqlDbType.Jsonb) { Value = payloadJson });
            cmd.Parameters.AddWithValue("now", now);
            await cmd.ExecuteNonQueryAsync(cancellationToken);

            var dto = new PolicyVersionDto(
                id, policyDomain, policyKey.Trim().ToUpperInvariant(), tier, nextVersion, effectiveFrom,
                initialStatus, boardResolutionRef?.Trim(), actor.UserId, approvedBy, smallBranchOverride,
                now, rollbackFromVersionId, payloadJson, now);

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "PolicyRules",
                initialStatus == "ACTIVE" ? "PublishPolicyVersion" : "SubmitPolicyVersionForApproval",
                "PolicyVersion",
                id.ToString(),
                $"Created {policyDomain}/{dto.PolicyKey} v{nextVersion} ({tier}) -> {initialStatus}.",
                BoardResolutionRef: boardResolutionRef,
                OverrideUsed: smallBranchOverride,
                AfterState: dto), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return (dto, dryRun);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<PolicyVersionDto> ApprovePolicyVersionAsync(Guid policyVersionId, CancellationToken cancellationToken)
    {
        var approver = actorContext.RequireRole(CooperativeRoles.Bookkeeper, CooperativeRoles.AuditOversight, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var target = await GetByIdForUpdateAsync(policyVersionId, cancellationToken);
            if (target.Status != "PENDING_APPROVAL")
            {
                throw new DomainRuleException("INVALID_POLICY_STATUS", $"Policy version is in status '{target.Status}' and cannot be approved.");
            }

            var smallBranchOverride = await tenancyService.IsSmallBranchOverrideEnabledAsync(cancellationToken) &&
                                      approver.IsInRole(CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
            if (target.PreparedByUserId == approver.UserId && !smallBranchOverride)
            {
                throw new ForbiddenOperationException("Maker-checker violation: Tier 2 financial policy requires a second distinct approver (Bookkeeper or Audit Oversight).");
            }

            // Preserve currently active version when approving a future-dated policy!
            if (target.EffectiveFrom <= clock.BusinessDate)
            {
                await SupersedePreviousActiveUpToDateAsync(target.PolicyDomain, target.PolicyKey, target.EffectiveFrom, cancellationToken);
            }

            await using var cmd = unitOfWork.Connection.CreateCommand();
            cmd.Transaction = unitOfWork.CurrentTransaction;
            cmd.CommandText = """
                UPDATE policy.policy_versions
                SET status = 'ACTIVE',
                    approved_by_user_id = @appr,
                    small_branch_override_used = @sbo
                WHERE id = @id;
                """;
            cmd.Parameters.AddWithValue("appr", approver.UserId);
            cmd.Parameters.AddWithValue("sbo", target.PreparedByUserId == approver.UserId && smallBranchOverride);
            cmd.Parameters.AddWithValue("id", target.Id);
            await cmd.ExecuteNonQueryAsync(cancellationToken);

            var updated = target with
            {
                Status = "ACTIVE",
                ApprovedByUserId = approver.UserId,
                SmallBranchOverrideUsed = target.PreparedByUserId == approver.UserId && smallBranchOverride
            };

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "PolicyRules",
                "ApprovePolicyVersion",
                "PolicyVersion",
                target.Id.ToString(),
                $"Approved {target.PolicyDomain}/{target.PolicyKey} v{target.VersionNo} (effective {target.EffectiveFrom:yyyy-MM-dd}).",
                BoardResolutionRef: target.BoardResolutionRef,
                OverrideUsed: updated.SmallBranchOverrideUsed,
                BeforeState: target,
                AfterState: updated), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return updated;
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<PolicyVersionDto> RejectPolicyVersionAsync(Guid policyVersionId, string? reason, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.Bookkeeper, CooperativeRoles.AuditOversight, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var target = await GetByIdForUpdateAsync(policyVersionId, cancellationToken);
            if (target.Status is not ("PENDING_APPROVAL" or "DRAFT"))
            {
                throw new DomainRuleException("INVALID_POLICY_STATUS", $"Policy version is in status '{target.Status}' and cannot be rejected/cancelled.");
            }

            await using (var cmd = unitOfWork.Connection.CreateCommand())
            {
                cmd.Transaction = unitOfWork.CurrentTransaction;
                cmd.CommandText = "UPDATE policy.policy_versions SET status = 'REJECTED', approved_by_user_id = @uid WHERE id = @id;";
                cmd.Parameters.AddWithValue("uid", actor.UserId);
                cmd.Parameters.AddWithValue("id", target.Id);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            var updated = target with { Status = "REJECTED", ApprovedByUserId = actor.UserId };
            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "PolicyRules",
                "RejectPolicyVersion",
                "PolicyVersion",
                target.Id.ToString(),
                $"Rejected/cancelled {target.PolicyDomain}/{target.PolicyKey} v{target.VersionNo}. Reason: {(string.IsNullOrWhiteSpace(reason) ? "Cancelled by officer" : reason.Trim())}.",
                BoardResolutionRef: target.BoardResolutionRef,
                BeforeState: target,
                AfterState: updated), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return updated;
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetControlledListsAsync(CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        var version = await TryGetActivePolicyAsync(PolicyDomains.ControlledList, "DEFAULT", clock.BusinessDate, cancellationToken);
        if (version is not null)
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(version.PayloadJson, JsonOptions);
            if (parsed is not null)
            {
                return parsed.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value, StringComparer.OrdinalIgnoreCase);
            }
        }

        return new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["membershipTypes"] = ["Regular", "Associate"],
            ["membershipStatuses"] = ["Active", "Inactive", "Withdrawn", "Deceased", "Suspended"],
            ["productsAndServices"] = ["Coco Peat", "Coco Coir", "Bukid Rice", "Trucking Services", "Lending Services", "Other"],
            ["trainingCategories"] = ["Cooperative Governance", "Financial Literacy", "Agriculture", "Coconut Processing", "Entrepreneurship", "Other"],
            ["paymentMethods"] = ["Cash", "Bank Transfer", "E-wallet", "Payroll Deduction", "Check", "Other"]
        };
    }

    public async Task<int> CountPendingPoliciesAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = "SELECT COUNT(*) FROM policy.policy_versions WHERE status = 'PENDING_APPROVAL';";
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken));
    }

    public async Task<(PolicyVersionDto Version, PolicyDryRunPreviewDto DryRun)> RollbackToVersionAsync(
        Guid sourceVersionId,
        DateOnly effectiveFrom,
        string boardResolutionRef,
        CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        await unitOfWork.OpenAsync(cancellationToken);
        var source = await GetByIdReadOnlyAsync(sourceVersionId, cancellationToken);
        return await CreateDraftPolicyAsync(
            source.PolicyDomain,
            source.PolicyKey,
            effectiveFrom,
            boardResolutionRef,
            source.PayloadJson,
            source.Id,
            cancellationToken);
    }

    public async Task<(PolicyVersionDto Version, LoanProductPolicyPayload Payload)> GetActiveLoanProductPolicyAsync(
        string productCode,
        DateOnly businessDate,
        CancellationToken cancellationToken)
    {
        var version = await GetActivePolicyAsync(PolicyDomains.LoanProduct, productCode.Trim().ToUpperInvariant(), businessDate, cancellationToken);
        var payload = JsonSerializer.Deserialize<LoanProductPolicyPayload>(version.PayloadJson, JsonOptions)
            ?? throw new DomainRuleException("CORRUPT_POLICY_PAYLOAD", $"Loan policy '{productCode}' payload could not be deserialized.");
        return (version, payload);
    }

    public async Task<OperatingTogglesPayload> GetOperatingTogglesAsync(CancellationToken cancellationToken)
    {
        var version = await TryGetActivePolicyAsync(PolicyDomains.OperatingToggles, "DEFAULT", clock.BusinessDate, cancellationToken);
        if (version is null)
        {
            return new OperatingTogglesPayload(false, true, true);
        }

        return JsonSerializer.Deserialize<OperatingTogglesPayload>(version.PayloadJson, JsonOptions)
            ?? new OperatingTogglesPayload(false, true, true);
    }

    public async Task<ApprovalMatrixPayload> GetApprovalMatrixAsync(CancellationToken cancellationToken)
    {
        var version = await TryGetActivePolicyAsync(PolicyDomains.ApprovalMatrix, "DEFAULT", clock.BusinessDate, cancellationToken);
        if (version is null)
        {
            return new ApprovalMatrixPayload(25_000m, 50_000m, true);
        }

        return JsonSerializer.Deserialize<ApprovalMatrixPayload>(version.PayloadJson, JsonOptions)
            ?? new ApprovalMatrixPayload(25_000m, 50_000m, true);
    }

    public async Task<MigsPolicyPayload> GetMigsPolicyAsync(CancellationToken cancellationToken)
    {
        var version = await TryGetActivePolicyAsync(PolicyDomains.MigsRule, "DEFAULT", clock.BusinessDate, cancellationToken);
        if (version is null)
        {
            return new MigsPolicyPayload(1_200m, 30, 1, true);
        }

        return JsonSerializer.Deserialize<MigsPolicyPayload>(version.PayloadJson, JsonOptions)
            ?? new MigsPolicyPayload(1_200m, 30, 1, true);
    }

    public async Task<IReadOnlyList<PolicyVersionDto>> ListPoliciesAsync(string? domain, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = string.IsNullOrWhiteSpace(domain)
            ? """
              SELECT id, policy_domain, policy_key, tier, version_no, effective_from, status, board_resolution_ref,
                     prepared_by_user_id, approved_by_user_id, small_branch_override_used, dry_run_passed_at_utc,
                     rollback_from_version_id, payload_jsonb::text, created_at_utc
              FROM policy.policy_versions
              ORDER BY policy_domain, policy_key, version_no DESC;
              """
            : """
              SELECT id, policy_domain, policy_key, tier, version_no, effective_from, status, board_resolution_ref,
                     prepared_by_user_id, approved_by_user_id, small_branch_override_used, dry_run_passed_at_utc,
                     rollback_from_version_id, payload_jsonb::text, created_at_utc
              FROM policy.policy_versions
              WHERE policy_domain = @dom
              ORDER BY policy_key, version_no DESC;
              """;
        if (!string.IsNullOrWhiteSpace(domain))
        {
            cmd.Parameters.AddWithValue("dom", domain.Trim().ToUpperInvariant());
        }

        var list = new List<PolicyVersionDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(ReadPolicy(reader));
        }

        return list;
    }

    private async Task<PolicyVersionDto> InsertInitialBaselinePolicyAsync(
        string domain,
        string key,
        object payloadObj,
        DateOnly effectiveFrom,
        string boardResolutionRef,
        Guid actorId,
        CancellationToken cancellationToken)
    {
        var existing = await TryGetActivePolicyAsync(domain, key, effectiveFrom, cancellationToken);
        if (existing is not null) return existing;

        var payloadJson = JsonSerializer.Serialize(payloadObj, JsonOptions);
        var tier = PolicyDryRunSimulator.ResolveTier(domain);
        var id = Guid.NewGuid();
        var now = clock.UtcNow;

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            INSERT INTO policy.policy_versions
                (id, policy_domain, policy_key, tier, version_no, effective_from, status, board_resolution_ref,
                 prepared_by_user_id, approved_by_user_id, small_branch_override_used, dry_run_passed_at_utc,
                 rollback_from_version_id, payload_jsonb, created_at_utc)
            VALUES
                (@id, @dom, @key, @tier, 1, @eff, 'ACTIVE', @br,
                 @prep, @prep, TRUE, @now, NULL, @payload, @now);
            """;
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("dom", domain);
        cmd.Parameters.AddWithValue("key", key);
        cmd.Parameters.AddWithValue("tier", tier);
        cmd.Parameters.AddWithValue("eff", effectiveFrom);
        cmd.Parameters.AddWithValue("br", boardResolutionRef.Trim());
        cmd.Parameters.AddWithValue("prep", actorId);
        cmd.Parameters.AddWithValue("now", now);
        cmd.Parameters.Add(new NpgsqlParameter("payload", NpgsqlDbType.Jsonb) { Value = payloadJson });
        await cmd.ExecuteNonQueryAsync(cancellationToken);

        return new PolicyVersionDto(id, domain, key, tier, 1, effectiveFrom, "ACTIVE", boardResolutionRef.Trim(), actorId, actorId, true, now, null, payloadJson, now);
    }

    private async Task<int> GetNextVersionNumberAsync(string domain, string key, CancellationToken cancellationToken)
    {
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = "SELECT COALESCE(MAX(version_no), 0) + 1 FROM policy.policy_versions WHERE policy_domain = @dom AND policy_key = @key;";
        cmd.Parameters.AddWithValue("dom", domain);
        cmd.Parameters.AddWithValue("key", key.Trim().ToUpperInvariant());
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken));
    }

    private async Task SupersedePreviousActiveUpToDateAsync(string domain, string key, DateOnly effectiveFrom, CancellationToken cancellationToken)
    {
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            UPDATE policy.policy_versions
            SET status = 'SUPERSEDED'
            WHERE policy_domain = @dom AND policy_key = @key AND status = 'ACTIVE' AND effective_from <= @eff;
            """;
        cmd.Parameters.AddWithValue("dom", domain);
        cmd.Parameters.AddWithValue("key", key.Trim().ToUpperInvariant());
        cmd.Parameters.AddWithValue("eff", effectiveFrom);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<PolicyVersionDto> GetActivePolicyAsync(string domain, string key, DateOnly businessDate, CancellationToken cancellationToken) =>
        await TryGetActivePolicyAsync(domain, key, businessDate, cancellationToken)
        ?? throw new NotFoundDomainException($"No active policy found for {domain}/{key} effective on or before {businessDate:yyyy-MM-dd}.");

    private async Task<PolicyVersionDto?> TryGetActivePolicyAsync(string domain, string key, DateOnly businessDate, CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, policy_domain, policy_key, tier, version_no, effective_from, status, board_resolution_ref,
                   prepared_by_user_id, approved_by_user_id, small_branch_override_used, dry_run_passed_at_utc,
                   rollback_from_version_id, payload_jsonb::text, created_at_utc
            FROM policy.policy_versions
            WHERE policy_domain = @dom AND policy_key = @key AND status = 'ACTIVE' AND effective_from <= @bdate
            ORDER BY effective_from DESC, version_no DESC
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("dom", domain);
        cmd.Parameters.AddWithValue("key", key);
        cmd.Parameters.AddWithValue("bdate", businessDate);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadPolicy(reader) : null;
    }

    private async Task<PolicyVersionDto> GetByIdForUpdateAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, policy_domain, policy_key, tier, version_no, effective_from, status, board_resolution_ref,
                   prepared_by_user_id, approved_by_user_id, small_branch_override_used, dry_run_passed_at_utc,
                   rollback_from_version_id, payload_jsonb::text, created_at_utc
            FROM policy.policy_versions
            WHERE id = @id
            FOR UPDATE;
            """;
        cmd.Parameters.AddWithValue("id", id);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new NotFoundDomainException($"Policy version '{id}' was not found.");
        }

        return ReadPolicy(reader);
    }

    private async Task<PolicyVersionDto> GetByIdReadOnlyAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, policy_domain, policy_key, tier, version_no, effective_from, status, board_resolution_ref,
                   prepared_by_user_id, approved_by_user_id, small_branch_override_used, dry_run_passed_at_utc,
                   rollback_from_version_id, payload_jsonb::text, created_at_utc
            FROM policy.policy_versions
            WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("id", id);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new NotFoundDomainException($"Policy version '{id}' was not found.");
        }

        return ReadPolicy(reader);
    }

    private static PolicyVersionDto ReadPolicy(NpgsqlDataReader reader) =>
        new(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetInt32(4),
            reader.GetFieldValue<DateOnly>(5),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.GetGuid(8),
            reader.IsDBNull(9) ? null : reader.GetGuid(9),
            reader.GetBoolean(10),
            reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11),
            reader.IsDBNull(12) ? null : reader.GetGuid(12),
            reader.GetString(13),
            reader.GetFieldValue<DateTimeOffset>(14));
}
