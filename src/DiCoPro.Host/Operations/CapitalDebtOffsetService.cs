using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.AuditPrivacy.Contracts;
using DiCoPro.Modules.CapitalDeposits.Contracts;
using DiCoPro.Modules.CommercialPatronage.Contracts;
using DiCoPro.Modules.Lending.Contracts;
using DiCoPro.Modules.Membership.Contracts;
using DiCoPro.Modules.PlatformTenancy.Contracts;

namespace DiCoPro.Host.Operations;

public sealed record CapitalDebtOffsetRequest(
    Guid MemberId,
    string TargetType, // LOAN | TRADE_AR
    Guid TargetId,
    decimal Amount,
    DateOnly? BusinessDate,
    string BoardResolutionRef,
    string Reason);

public sealed record CapitalDebtOffsetResult(
    Guid MemberId,
    string TargetType,
    Guid TargetId,
    decimal OffsetAmount,
    Guid CapitalLedgerEntryId,
    Guid JournalEntryId,
    string VoucherNo);

/// <summary>
/// Coordinates RA 9520 Share Capital (CBU) debt offset against a member's unpaid Loan or Trade AR
/// in a single ACID transaction, strictly preserving canonical lock ordering (Loan/Invoice -> Capital -> GL)
/// and zero cross-module circular DI.
/// </summary>
public sealed class CapitalDebtOffsetService(
    IUnitOfWork unitOfWork,
    IBusinessClock clock,
    IActorContext actorContext,
    IPlatformTenancyService tenancyService,
    IMembershipService membershipService,
    ILendingService lendingService,
    ICommercialPatronageService commercialService,
    ICapitalDepositsService capitalService,
    IAccountingGlService accountingGl,
    IAuditPrivacyService auditService)
{
    public async Task<CapitalDebtOffsetResult> ExecuteCbuDebtOffsetAsync(
        CapitalDebtOffsetRequest request,
        CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);

        var targetType = (request.TargetType ?? string.Empty).Trim().ToUpperInvariant();
        if (targetType is not ("LOAN" or "TRADE_AR"))
        {
            throw new DomainRuleException("INVALID_OFFSET_TARGET", "TargetType must be LOAN or TRADE_AR.");
        }

        if (string.IsNullOrWhiteSpace(request.BoardResolutionRef) || string.IsNullOrWhiteSpace(request.Reason))
        {
            throw new DomainRuleException("OFFSET_AUTHORIZATION_REQUIRED", "Board Resolution Reference and reason are required for CBU debt offset.");
        }

        var amt = Money.Php(request.Amount).Amount;
        if (amt <= 0m)
        {
            throw new DomainRuleException("INVALID_OFFSET_AMOUNT", "Debt offset amount must be positive.");
        }

        var businessDate = request.BusinessDate ?? clock.BusinessDate;

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var member = await membershipService.GetMemberSummaryByIdAsync(request.MemberId, cancellationToken);
            var eventId = $"CBU-OFF-{Guid.NewGuid()}";
            string targetRef;
            string creditRole;
            Guid? loanId = null;

            // 1. Lock target Loan or Commercial Invoice FIRST (canonical lock order: Loan/Commercial -> Capital -> GL)
            if (targetType == "LOAN")
            {
                var (updatedLoan, _) = await lendingService.ApplyCapitalDebtOffsetInActiveTxAsync(request.TargetId, amt, cancellationToken);
                if (updatedLoan.MemberId != member.Id)
                {
                    throw new DomainRuleException("MEMBER_MISMATCH", $"Loan '{updatedLoan.LoanNo}' does not belong to member '{member.MemberCode}'.");
                }

                targetRef = updatedLoan.LoanNo;
                creditRole = SystemAccountRoles.LoansReceivable;
                loanId = updatedLoan.Id;
            }
            else
            {
                var (updatedInv, _) = await commercialService.ApplyCapitalDebtOffsetToInvoiceInActiveTxAsync(request.TargetId, amt, cancellationToken);
                if (updatedInv.MemberId != member.Id)
                {
                    throw new DomainRuleException("MEMBER_MISMATCH", $"Invoice '{updatedInv.InvoiceNo}' does not belong to member '{member.MemberCode}'.");
                }

                targetRef = updatedInv.InvoiceNo;
                creditRole = SystemAccountRoles.TradeAccountsReceivable;
            }

            // 2. Post balanced GL: Dr Members' Share Capital / Cr Loans Receivable (or Trade AR)
            var desc = $"RA 9520 CBU Debt Offset for {member.MemberCode} against {targetType} {targetRef} (BR {request.BoardResolutionRef.Trim()}): {request.Reason.Trim()}";
            var jv = await accountingGl.PostOperationalEntryInActiveTxAsync(new PostJournalCommand(
                businessDate,
                desc,
                "CapitalDeposits",
                "CbuDebtOffset",
                eventId,
                [
                    new JournalLineInput(null, SystemAccountRoles.MembersShareCapital, amt, 0m, MemberId: member.Id, LoanId: loanId, Memo: desc),
                    new JournalLineInput(null, creditRole, 0m, amt, MemberId: member.Id, LoanId: loanId, Memo: desc)
                ],
                ForcePosted: true), cancellationToken);

            // 3. Debit member CBU subledger atomically
            var capEntry = await capitalService.DebitForDebtOffsetInActiveTxAsync(
                member.Id, CapitalAccountTypes.Cbu, businessDate, amt, eventId, jv.Id, request.BoardResolutionRef.Trim(), cancellationToken);

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "CapitalDeposits",
                "ExecuteCbuDebtOffset",
                "CapitalDebtOffset",
                capEntry.Id.ToString(),
                $"Applied {amt:N2} CBU debt offset for {member.MemberCode} against {targetType} {targetRef} (JV {jv.VoucherNo}).",
                ReferenceNo: targetRef,
                BoardResolutionRef: request.BoardResolutionRef.Trim()), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return new CapitalDebtOffsetResult(member.Id, targetType, request.TargetId, amt, capEntry.Id, jv.Id, jv.VoucherNo);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }
}
