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
        actorContext.RequireAuthenticated();
        var office = await tenancyService.GetOfficeProfileAsync(cancellationToken);
        var docNo = await NextDocumentNoAsync("PS", request.BusinessDate, cancellationToken);
        var amount = Money.Php(request.Amount).Amount;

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
                    col.Item().Text($"Payor: {request.PayorName}" + (string.IsNullOrWhiteSpace(request.MemberCode) ? "" : $" ({request.MemberCode})")).SemiBold();
                    col.Item().Text($"Business Date: {request.BusinessDate:yyyy-MM-dd}   |   Category: {request.PaymentCategory}");
                    col.Item().Text($"Physical BIR OR Ref: {request.PhysicalOrRef ?? "N/A"}   |   Internal Ref: {request.InternalReferenceNo ?? docNo}");
                    col.Item().PaddingTop(6).Border(1).BorderColor(BorderHex).Padding(8).Row(r =>
                    {
                        r.RelativeItem().Text("TOTAL AMOUNT RECEIVED").SemiBold().FontColor(PrimaryHex);
                        r.ConstantItem(140).AlignRight().Text($"PHP {amount:N2}").Bold().FontSize(12).FontColor(PrimaryHex);
                    });
                    if (!string.IsNullOrWhiteSpace(request.Remarks))
                    {
                        col.Item().Text($"Remarks: {request.Remarks}").FontColor(MutedHex);
                    }
                });
                page.Footer().Element(c => ComposePrivacyFooter(c, docNo));
            });
        }).GeneratePdf();

        return await RecordAndReturnPdfAsync("PAYMENT_SLIP", docNo, $"{docNo}.pdf", request.MemberId, request.InternalReferenceNo ?? docNo, request.PhysicalOrRef, bytes, cancellationToken);
    }

    public async Task<RenderedPdfDocument> GenerateCashVoucherPdfAsync(CashVoucherRequest request, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        var office = await tenancyService.GetOfficeProfileAsync(cancellationToken);
        var docNo = await NextDocumentNoAsync("CV", request.BusinessDate, cancellationToken);
        var amount = Money.Php(request.Amount).Amount;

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
                    col.Item().Text($"Payee: {request.PayeeName}").SemiBold();
                    col.Item().Text($"Date: {request.BusinessDate:yyyy-MM-dd}   |   Physical CV Ref: {request.PhysicalCvRef ?? "N/A"}");
                    col.Item().Text($"Particulars: {request.Description}");
                    col.Item().PaddingTop(6).Border(1).BorderColor(BorderHex).Padding(8).Row(r =>
                    {
                        r.RelativeItem().Text("AMOUNT DISBURSED").SemiBold().FontColor(PrimaryHex);
                        r.ConstantItem(140).AlignRight().Text($"PHP {amount:N2}").Bold().FontSize(12).FontColor(PrimaryHex);
                    });
                });
                page.Footer().Element(c => ComposePrivacyFooter(c, docNo));
            });
        }).GeneratePdf();

        return await RecordAndReturnPdfAsync("CASH_VOUCHER", docNo, $"{docNo}.pdf", null, request.InternalReferenceNo ?? docNo, request.PhysicalCvRef, bytes, cancellationToken);
    }

    public async Task<RenderedPdfDocument> GenerateLoanDisclosurePdfAsync(Guid loanId, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        var office = await tenancyService.GetOfficeProfileAsync(cancellationToken);
        var loan = await lendingService.GetLoanByIdAsync(loanId, cancellationToken);
        var member = await membershipService.GetMemberSummaryByIdAsync(loan.MemberId, cancellationToken);
        var schedule = await lendingService.GetLoanScheduleAsync(loanId, includeSuperseded: false, cancellationToken);
        var docNo = await NextDocumentNoAsync("LD", clock.BusinessDate, cancellationToken);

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
                    col.Item().Text($"Principal: PHP {loan.PrincipalAmount:N2}   |   Service Charge: PHP {loan.ServiceChargeAmount:N2}   |   Savings Retention: PHP {loan.SavingsRetentionAmount:N2}   |   Net Proceeds: PHP {loan.NetProceedsAmount:N2}").SemiBold();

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
                page.Footer().Element(c => ComposePrivacyFooter(c, docNo));
            });
        }).GeneratePdf();

        return await RecordAndReturnPdfAsync("LOAN_DISCLOSURE", docNo, $"{loan.LoanNo}-disclosure.pdf", loan.MemberId, loan.Id.ToString(), loan.LoanNo, bytes, cancellationToken);
    }

    public async Task<RenderedPdfDocument> GenerateMemberSoaPdfAsync(Guid memberId, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        var office = await tenancyService.GetOfficeProfileAsync(cancellationToken);
        var member = await membershipService.GetMemberSummaryByIdAsync(memberId, cancellationToken);
        var cbu = await capitalService.GetMemberBalanceAsync(memberId, CapitalAccountTypes.Cbu, cancellationToken);
        var savings = await capitalService.GetMemberBalanceAsync(memberId, CapitalAccountTypes.Savings, cancellationToken);
        var loans = await lendingService.ListLoansAsync(memberId, null, cancellationToken);
        var openTradeAr = await commercialService.GetMemberOpenTradeArAsync(memberId, cancellationToken);
        var totalLoanPrincipal = loans.Where(l => l.Status is LoanStatuses.Active or LoanStatuses.PastDue or LoanStatuses.Restructured).Sum(l => l.RemainingPrincipal);
        var docNo = await NextDocumentNoAsync("SOA", clock.BusinessDate, cancellationToken);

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
                page.Footer().Element(c => ComposePrivacyFooter(c, docNo));
            });
        }).GeneratePdf();

        return await RecordAndReturnPdfAsync("MEMBER_SOA", docNo, $"{member.MemberCode}-soa.pdf", memberId, memberId.ToString(), member.MemberCode, bytes, cancellationToken);
    }

    public async Task<RenderedPdfDocument> GenerateTrialBalancePdfAsync(CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        var office = await tenancyService.GetOfficeProfileAsync(cancellationToken);
        var tb = await accountingGl.GetTrialBalanceAsync(cancellationToken);
        var docNo = await NextDocumentNoAsync("TB", tb.AsOfBusinessDate, cancellationToken);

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
                page.Footer().Element(c => ComposePrivacyFooter(c, docNo));
            });
        }).GeneratePdf();

        return await RecordAndReturnPdfAsync("TRIAL_BALANCE", docNo, $"trial-balance-{tb.AsOfBusinessDate:yyyyMMdd}.pdf", null, tb.AsOfBusinessDate.ToString("yyyy-MM-dd"), docNo, bytes, cancellationToken);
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

    private static void ComposePrivacyFooter(IContainer container, string docNo)
    {
        container.BorderTop(0.5f).BorderColor(BorderHex).PaddingTop(4).Row(r =>
        {
            r.RelativeItem().Text("CONFIDENTIAL — RA 10173 Data Privacy Act Notice: Authorized Cooperative Official Copy Only.").FontSize(7).FontColor(MutedHex);
            r.ConstantItem(100).AlignRight().Text(docNo).FontSize(7).FontColor(MutedHex);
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
