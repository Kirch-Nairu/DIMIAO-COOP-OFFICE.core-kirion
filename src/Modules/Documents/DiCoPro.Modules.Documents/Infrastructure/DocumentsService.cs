using System.Security.Cryptography;
using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.AuditPrivacy.Contracts;
using DiCoPro.Modules.CapitalDeposits.Contracts;
using DiCoPro.Modules.CommercialPatronage.Contracts;
using DiCoPro.Modules.Documents.Contracts;
using DiCoPro.Modules.Lending.Contracts;
using DiCoPro.Modules.Membership.Contracts;
using DiCoPro.Modules.PlatformTenancy.Contracts;
using DiCoPro.Modules.Treasury.Contracts;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace DiCoPro.Modules.Documents.Infrastructure;

public sealed class DocumentsService(
    IUnitOfWork unitOfWork,
    IBusinessClock clock,
    IActorContext actorContext,
    IPlatformTenancyService tenancyService,
    IMembershipService membershipService,
    ICapitalDepositsService capitalService,
    ILendingService lendingService,
    ICommercialPatronageService commercialService,
    ITreasuryService treasuryService,
    IAccountingGlService accountingGl,
    IAuditPrivacyService auditService) : IDocumentsService
{
    private const string PrimaryHex = "#24364B";
    private const string BorderHex = "#D0D5DD";
    private const string MutedHex = "#596375";

    static DocumentsService()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public async Task<RenderedPdfDocument> GeneratePaymentSlipPdfAsync(PaymentSlipRequest request, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(
            CooperativeRoles.Cashier, CooperativeRoles.SalesClerk, CooperativeRoles.LoanOfficer,
            CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);

        var tx = await ResolveAuthoritativeCashTransactionAsync(request.CashTransactionId, request.SourceEventId, expectedDirection: "RECEIPT", cancellationToken);
        var office = await tenancyService.GetOfficeProfileAsync(cancellationToken);
        var memberCode = tx.MemberId.HasValue
            ? (await membershipService.GetMemberSummaryByIdAsync(tx.MemberId.Value, cancellationToken)).MemberCode
            : null;
        var docNo = await NextDocumentNoAsync("PS", tx.BusinessDate, cancellationToken);
        var generatedAt = clock.UtcNow;

        var bytes = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A5.Landscape());
                page.Margin(24);
                page.DefaultTextStyle(x => x.FontFamily("Arial").FontSize(9).FontColor("#20252B"));
                page.Header().Element(c => ComposeHeader(c, office, "OFFICIAL PAYMENT RECEIPT / SLIP", docNo));
                page.Content().PaddingVertical(10).Column(col =>
                {
                    col.Spacing(6);
                    col.Item().Text($"Payor: {tx.CounterpartyName}" + (string.IsNullOrWhiteSpace(memberCode) ? "" : $" ({memberCode})")).SemiBold();
                    col.Item().Text($"Business Date: {tx.BusinessDate:yyyy-MM-dd}   |   Source Module: {tx.SourceModule}");
                    col.Item().Text($"Physical BIR OR Ref: {tx.OrCvRef ?? "N/A"}   |   Treasury Ref: {tx.ReferenceNo}");
                    col.Item().PaddingTop(6).Border(1).BorderColor(BorderHex).Padding(8).Row(r =>
                    {
                        r.RelativeItem().Text("TOTAL AMOUNT RECEIVED").SemiBold().FontColor(PrimaryHex);
                        r.ConstantItem(140).AlignRight().Text($"PHP {tx.Amount:N2}").Bold().FontSize(12).FontColor(PrimaryHex);
                    });
                    if (!string.IsNullOrWhiteSpace(request.Remarks))
                    {
                        col.Item().Text($"Remarks: {request.Remarks.Trim()}").FontColor(MutedHex);
                    }
                });
                page.Footer().Element(c => ComposePrivacyFooter(c, docNo, actor, generatedAt));
            });
        }).GeneratePdf();

        return await RecordAndReturnPdfAsync("PAYMENT_SLIP", docNo, $"{docNo}.pdf", tx.MemberId, tx.Id.ToString(), tx.OrCvRef ?? tx.ReferenceNo, bytes, logPiiExport: false, cancellationToken);
    }

    public async Task<RenderedPdfDocument> GenerateCashVoucherPdfAsync(CashVoucherRequest request, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(
            CooperativeRoles.Cashier, CooperativeRoles.LoanOfficer,
            CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);

        var tx = await ResolveAuthoritativeCashTransactionAsync(request.CashTransactionId, request.SourceEventId, expectedDirection: "DISBURSEMENT", cancellationToken);
        var office = await tenancyService.GetOfficeProfileAsync(cancellationToken);
        var docNo = await NextDocumentNoAsync("CV", tx.BusinessDate, cancellationToken);
        var generatedAt = clock.UtcNow;

        var bytes = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A5.Landscape());
                page.Margin(24);
                page.DefaultTextStyle(x => x.FontFamily("Arial").FontSize(9).FontColor("#20252B"));
                page.Header().Element(c => ComposeHeader(c, office, "CASH DISBURSEMENT VOUCHER", docNo));
                page.Content().PaddingVertical(10).Column(col =>
                {
                    col.Spacing(6);
                    col.Item().Text($"Payee: {tx.CounterpartyName}").SemiBold();
                    col.Item().Text($"Date: {tx.BusinessDate:yyyy-MM-dd}   |   Physical CV Ref: {tx.OrCvRef ?? "N/A"}   |   Treasury Ref: {tx.ReferenceNo}");
                    col.Item().Text($"Particulars: {(string.IsNullOrWhiteSpace(request.DescriptionOverride) ? $"{tx.SourceModule} disbursement ({tx.SourceEventId})" : request.DescriptionOverride.Trim())}");
                    col.Item().PaddingTop(6).Border(1).BorderColor(BorderHex).Padding(8).Row(r =>
                    {
                        r.RelativeItem().Text("AMOUNT DISBURSED").SemiBold().FontColor(PrimaryHex);
                        r.ConstantItem(140).AlignRight().Text($"PHP {tx.Amount:N2}").Bold().FontSize(12).FontColor(PrimaryHex);
                    });
                });
                page.Footer().Element(c => ComposePrivacyFooter(c, docNo, actor, generatedAt));
            });
        }).GeneratePdf();

        return await RecordAndReturnPdfAsync("CASH_VOUCHER", docNo, $"{docNo}.pdf", tx.MemberId, tx.Id.ToString(), tx.OrCvRef ?? tx.ReferenceNo, bytes, logPiiExport: false, cancellationToken);
    }

    public async Task<RenderedPdfDocument> GenerateLoanDisclosurePdfAsync(Guid loanId, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(
            CooperativeRoles.LoanOfficer, CooperativeRoles.Bookkeeper,
            CooperativeRoles.BranchHead, CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);

        var office = await tenancyService.GetOfficeProfileAsync(cancellationToken);
        var loan = await lendingService.GetLoanByIdAsync(loanId, cancellationToken);
        var member = await membershipService.GetMemberSummaryByIdAsync(loan.MemberId, cancellationToken);
        var schedule = await lendingService.GetLoanScheduleAsync(loanId, includeSuperseded: false, cancellationToken);
        var docNo = await NextDocumentNoAsync("LD", clock.BusinessDate, cancellationToken);
        var generatedAt = clock.UtcNow;

        var bytes = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(28);
                page.DefaultTextStyle(x => x.FontFamily("Arial").FontSize(9).FontColor("#20252B"));
                page.Header().Element(c => ComposeHeader(c, office, "LOAN RELEASE DISCLOSURE & AMORTIZATION SCHEDULE", docNo));
                page.Content().PaddingVertical(10).Column(col =>
                {
                    col.Spacing(8);
                    col.Item().Text($"Borrower: {member.FullName} ({member.MemberCode})").SemiBold();
                    col.Item().Text($"Loan No: {loan.LoanNo}   |   Product: {loan.ProductCode} ({loan.InterestMethod})   |   Status: {loan.Status}");
                    col.Item().Text($"Principal: PHP {loan.PrincipalAmount:N2}   |   Service Charge: PHP {loan.ServiceChargeAmount:N2}   |   Savings Retention: PHP {loan.SavingsRetentionAmount:N2}   |   CBU Retention: PHP {loan.CbuRetentionAmount:N2}   |   Net Proceeds: PHP {loan.NetProceedsAmount:N2}").SemiBold();

                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(cols =>
                        {
                            cols.ConstantColumn(35);
                            cols.RelativeColumn(2);
                            cols.RelativeColumn(2);
                            cols.RelativeColumn(2);
                            cols.RelativeColumn(2);
                        });
                        table.Header(h =>
                        {
                            h.Cell().Background("#F7F7F5").Padding(4).Text("#").SemiBold();
                            h.Cell().Background("#F7F7F5").Padding(4).Text("Due Date").SemiBold();
                            h.Cell().Background("#F7F7F5").Padding(4).AlignRight().Text("Principal").SemiBold();
                            h.Cell().Background("#F7F7F5").Padding(4).AlignRight().Text("Interest").SemiBold();
                            h.Cell().Background("#F7F7F5").Padding(4).AlignRight().Text("Total Due").SemiBold();
                        });
                        foreach (var row in schedule)
                        {
                            table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(4).Text(row.InstallmentNo.ToString());
                            table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(4).Text(row.DueDate.ToString("yyyy-MM-dd"));
                            table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(4).AlignRight().Text($"PHP {row.PrincipalDue:N2}");
                            table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(4).AlignRight().Text($"PHP {row.InterestDue:N2}");
                            table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(4).AlignRight().Text($"PHP {(row.PrincipalDue + row.InterestDue):N2}");
                        }
                    });
                });
                page.Footer().Element(c => ComposePrivacyFooter(c, docNo, actor, generatedAt));
            });
        }).GeneratePdf();

        return await RecordAndReturnPdfAsync("LOAN_DISCLOSURE", docNo, $"{loan.LoanNo}-disclosure.pdf", loan.MemberId, loan.Id.ToString(), loan.LoanNo, bytes, logPiiExport: true, cancellationToken);
    }

    public async Task<RenderedPdfDocument> GenerateMemberSoaPdfAsync(Guid memberId, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(
            CooperativeRoles.LoanOfficer, CooperativeRoles.Bookkeeper,
            CooperativeRoles.BranchHead, CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);

        var office = await tenancyService.GetOfficeProfileAsync(cancellationToken);
        var member = await membershipService.GetMemberSummaryByIdAsync(memberId, cancellationToken);
        var cbu = await capitalService.GetMemberBalanceAsync(memberId, CapitalAccountTypes.Cbu, cancellationToken);
        var savings = await capitalService.GetMemberBalanceAsync(memberId, CapitalAccountTypes.Savings, cancellationToken);
        var loans = await lendingService.ListLoansAsync(memberId, null, cancellationToken);
        var openTradeAr = await commercialService.GetMemberOpenTradeArAsync(memberId, cancellationToken);
        var totalLoanPrincipal = loans.Where(l => l.Status is LoanStatuses.Active or LoanStatuses.PastDue or LoanStatuses.Restructured).Sum(l => l.RemainingPrincipal);
        var docNo = await NextDocumentNoAsync("SOA", clock.BusinessDate, cancellationToken);
        var generatedAt = clock.UtcNow;

        var bytes = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(28);
                page.DefaultTextStyle(x => x.FontFamily("Arial").FontSize(9).FontColor("#20252B"));
                page.Header().Element(c => ComposeHeader(c, office, "MEMBER STATEMENT OF ACCOUNT (SOA)", docNo));
                page.Content().PaddingVertical(10).Column(col =>
                {
                    col.Spacing(8);
                    col.Item().Text($"Member: {member.FullName}   |   ID: {member.MemberCode}   |   Status: {member.MembershipStatus}").SemiBold();
                    col.Item().Text($"As Of Business Date: {clock.BusinessDate:yyyy-MM-dd}");
                    col.Item().Border(1).BorderColor(BorderHex).Padding(8).Column(box =>
                    {
                        box.Spacing(4);
                        box.Item().Text($"Share Capital (CBU) Balance: PHP {cbu:N2}");
                        box.Item().Text($"Member Savings Deposit Balance: PHP {savings:N2}");
                        box.Item().Text($"Active Loans Remaining Principal: PHP {totalLoanPrincipal:N2}");
                        box.Item().Text($"Open Commercial Trade AR Balance: PHP {openTradeAr:N2}");
                    });
                });
                page.Footer().Element(c => ComposePrivacyFooter(c, docNo, actor, generatedAt));
            });
        }).GeneratePdf();

        return await RecordAndReturnPdfAsync("MEMBER_SOA", docNo, $"{member.MemberCode}-soa.pdf", memberId, memberId.ToString(), member.MemberCode, bytes, logPiiExport: true, cancellationToken);
    }

    public async Task<RenderedPdfDocument> GenerateTrialBalancePdfAsync(CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(
            CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead,
            CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);

        var office = await tenancyService.GetOfficeProfileAsync(cancellationToken);
        var tb = await accountingGl.GetTrialBalanceAsync(cancellationToken);
        var docNo = await NextDocumentNoAsync("TB", tb.AsOfBusinessDate, cancellationToken);
        var generatedAt = clock.UtcNow;

        var bytes = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(28);
                page.DefaultTextStyle(x => x.FontFamily("Arial").FontSize(8.5f).FontColor("#20252B"));
                page.Header().Element(c => ComposeHeader(c, office, "GENERAL LEDGER TRIAL BALANCE", docNo));
                page.Content().PaddingVertical(10).Column(col =>
                {
                    col.Spacing(8);
                    col.Item().Text($"As Of: {tb.AsOfBusinessDate:yyyy-MM-dd}   |   Total Debits: PHP {tb.TotalDebits:N2}   |   Total Credits: PHP {tb.TotalCredits:N2}   |   Diff: PHP {tb.TrialBalanceDifference:N2}").SemiBold();
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(cols =>
                        {
                            cols.ConstantColumn(60);
                            cols.RelativeColumn(3);
                            cols.RelativeColumn(1.5f);
                            cols.RelativeColumn(1.5f);
                        });
                        table.Header(h =>
                        {
                            h.Cell().Background("#F7F7F5").Padding(3).Text("Code").SemiBold();
                            h.Cell().Background("#F7F7F5").Padding(3).Text("Account Title").SemiBold();
                            h.Cell().Background("#F7F7F5").Padding(3).AlignRight().Text("Debits").SemiBold();
                            h.Cell().Background("#F7F7F5").Padding(3).AlignRight().Text("Credits").SemiBold();
                        });
                        foreach (var r in tb.Rows.Where(x => x.TotalDebits > 0m || x.TotalCredits > 0m))
                        {
                            table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(3).Text(r.AccountCode);
                            table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(3).Text(r.AccountTitle);
                            table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(3).AlignRight().Text($"PHP {r.TotalDebits:N2}");
                            table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(3).AlignRight().Text($"PHP {r.TotalCredits:N2}");
                        }
                    });
                });
                page.Footer().Element(c => ComposePrivacyFooter(c, docNo, actor, generatedAt));
            });
        }).GeneratePdf();

        return await RecordAndReturnPdfAsync("TRIAL_BALANCE", docNo, $"trial-balance-{tb.AsOfBusinessDate:yyyyMMdd}.pdf", null, tb.AsOfBusinessDate.ToString("yyyy-MM-dd"), docNo, bytes, logPiiExport: false, cancellationToken);
    }

    private async Task<CashTransactionDto> ResolveAuthoritativeCashTransactionAsync(
        Guid? cashTransactionId,
        string? sourceEventId,
        string expectedDirection,
        CancellationToken cancellationToken)
    {
        CashTransactionDto? tx;
        if (cashTransactionId.HasValue)
        {
            tx = await treasuryService.GetTransactionByIdAsync(cashTransactionId.Value, cancellationToken);
        }
        else if (!string.IsNullOrWhiteSpace(sourceEventId))
        {
            tx = await treasuryService.FindTransactionBySourceEventIdAsync(sourceEventId.Trim(), cancellationToken);
        }
        else
        {
            throw new DomainRuleException("TRANSACTION_REFERENCE_REQUIRED", "Specify a persisted CashTransactionId or SourceEventId to render an official receipt or voucher.");
        }

        if (tx is null)
        {
            throw new NotFoundDomainException($"Authoritative treasury transaction was not found for '{sourceEventId}'.");
        }

        if (!string.Equals(tx.Direction, expectedDirection, StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainRuleException(
                "TRANSACTION_DIRECTION_MISMATCH",
                $"Transaction '{tx.ReferenceNo}' has direction '{tx.Direction}', expected '{expectedDirection}'.");
        }

        return tx;
    }

    private static void ComposeHeader(IContainer container, OfficeProfileDto office, string title, string docNo)
    {
        container.BorderBottom(1.5f).BorderColor(PrimaryHex).PaddingBottom(6).Row(row =>
        {
            row.RelativeItem().Column(col =>
            {
                col.Item().Text(office.CooperativeName).Bold().FontSize(12).FontColor(PrimaryHex);
                col.Item().Text($"{office.BranchName} | CDA Reg: {office.CdaRegistrationNo} | {office.Municipality}, {office.Province}").FontSize(8).FontColor(MutedHex);
                col.Item().PaddingTop(3).Text(title).SemiBold().FontSize(10).FontColor("#20252B");
            });
            row.ConstantItem(130).AlignRight().Column(col =>
            {
                col.Item().Text($"Doc No: {docNo}").Bold().FontSize(8.5f).FontColor(PrimaryHex);
            });
        });
    }

    private static void ComposePrivacyFooter(IContainer container, string docNo, AuthenticatedActor actor, DateTimeOffset generatedAtUtc)
    {
        container.BorderTop(0.5f).BorderColor(BorderHex).PaddingTop(4).Row(r =>
        {
            r.RelativeItem().Text($"Generated by {actor.Username} ({actor.Role}) at {generatedAtUtc:yyyy-MM-dd HH:mm:ss} UTC | CONFIDENTIAL — RA 10173").FontSize(6.8f).FontColor(MutedHex);
            r.ConstantItem(95).AlignRight().Text(docNo).FontSize(7).FontColor(MutedHex);
        });
    }

    private async Task<string> NextDocumentNoAsync(string prefix, DateOnly bdate, CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = "SELECT nextval('documents.doc_no_seq');";
        var seq = Convert.ToInt64(await cmd.ExecuteScalarAsync(cancellationToken));
        return $"{prefix}-{bdate:yyyy}-{seq:D6}";
    }

    private async Task<RenderedPdfDocument> RecordAndReturnPdfAsync(
        string docType,
        string docNo,
        string fileName,
        Guid? memberId,
        string entityId,
        string? serialRef,
        byte[] pdfBytes,
        bool logPiiExport,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireAuthenticated();
        var hash = Convert.ToHexString(SHA256.HashData(pdfBytes)).ToLowerInvariant();
        var now = clock.UtcNow;

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await using (var cmd = unitOfWork.Connection.CreateCommand())
            {
                cmd.Transaction = unitOfWork.CurrentTransaction;
                cmd.CommandText = """
                    INSERT INTO documents.issued_documents
                        (id, document_no, document_type, member_id, reference_entity_id, physical_serial_ref,
                         sha256_hash, issued_by_user_id, issued_at_utc)
                    VALUES
                        (@id, @dno, @dtype, @mid, @eid, @sref, @hash, @uid, @now);
                    """;
                cmd.Parameters.AddWithValue("id", Guid.NewGuid());
                cmd.Parameters.AddWithValue("dno", docNo);
                cmd.Parameters.AddWithValue("dtype", docType);
                cmd.Parameters.AddWithValue("mid", (object?)memberId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("eid", entityId);
                cmd.Parameters.AddWithValue("sref", (object?)serialRef ?? DBNull.Value);
                cmd.Parameters.AddWithValue("hash", hash);
                cmd.Parameters.AddWithValue("uid", actor.UserId);
                cmd.Parameters.AddWithValue("now", now);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            if (logPiiExport && memberId.HasValue)
            {
                await auditService.WritePiiAccessAsync(new WritePiiAccessCommand(
                    $"PDF_EXPORT_{docType}",
                    memberId.Value,
                    $"Official cooperative PDF generated ({docNo})"), cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Documents",
                $"Generate_{docType}",
                "IssuedDocument",
                docNo,
                $"Generated PDF document {docNo} ({docType}, {pdfBytes.Length} bytes, SHA-256: {hash[..12]}...).",
                ReferenceNo: serialRef ?? docNo), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return new RenderedPdfDocument(docNo, fileName, hash, pdfBytes);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }
}
