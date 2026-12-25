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

        LoanPaymentDto? loanPayment = null;
        LoanDto? loan = null;
        if (string.Equals(tx.SourceModule, "Lending", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(tx.SourceEventId))
        {
            var rawId = tx.SourceEventId.StartsWith("PAYOFF-", StringComparison.OrdinalIgnoreCase)
                ? tx.SourceEventId["PAYOFF-".Length..]
                : tx.SourceEventId.StartsWith("PAY-", StringComparison.OrdinalIgnoreCase)
                    ? tx.SourceEventId["PAY-".Length..]
                    : tx.SourceEventId;
            if (Guid.TryParse(rawId, out var payId))
            {
                loanPayment = await lendingService.FindLoanPaymentByIdAsync(payId, cancellationToken);
                if (loanPayment is not null)
                {
                    loan = await lendingService.GetLoanByIdAsync(loanPayment.LoanId, cancellationToken);
                }
            }
        }

        var docNo = await NextDocumentNoAsync("PS", tx.BusinessDate, cancellationToken);
        var generatedAt = clock.UtcNow;

        var bytes = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A5.Landscape());
                page.Margin(22);
                page.DefaultTextStyle(x => x.FontFamily("Arial").FontSize(8.5f).FontColor("#20252B"));
                page.Header().Element(c => ComposeHeader(c, office, "OFFICIAL PAYMENT RECEIPT / SLIP", docNo));
                page.Content().PaddingVertical(8).Column(col =>
                {
                    col.Spacing(5);
                    col.Item().Text($"Payor: {tx.CounterpartyName}" + (string.IsNullOrWhiteSpace(memberCode) ? "" : $" ({memberCode})")).SemiBold();
                    col.Item().Text($"Business Date: {tx.BusinessDate:yyyy-MM-dd}   |   Source Module: {tx.SourceModule}");
                    col.Item().Text($"Physical BIR OR Ref: {tx.OrCvRef ?? "N/A"}   |   Treasury Ref: {tx.ReferenceNo}");

                    if (loanPayment is not null && loan is not null)
                    {
                        col.Item().PaddingTop(4).Border(1).BorderColor(BorderHex).Padding(6).Column(split =>
                        {
                            split.Spacing(2);
                            split.Item().Text($"Loan Payment Breakdown — {loan.LoanNo} ({loanPayment.ReferenceNo})").SemiBold().FontColor(PrimaryHex);
                            split.Item().Row(r =>
                            {
                                r.RelativeItem().Text("Principal Paid");
                                r.ConstantItem(120).AlignRight().Text($"PHP {loanPayment.PrincipalAllocated:N2}");
                            });
                            split.Item().Row(r =>
                            {
                                r.RelativeItem().Text("Interest Paid");
                                r.ConstantItem(120).AlignRight().Text($"PHP {loanPayment.InterestAllocated:N2}");
                            });
                            split.Item().Row(r =>
                            {
                                r.RelativeItem().Text("Penalty / Surcharges Paid");
                                r.ConstantItem(120).AlignRight().Text($"PHP {loanPayment.PenaltyAllocated:N2}");
                            });
                            split.Item().BorderTop(0.5f).BorderColor(BorderHex).PaddingTop(2).Row(r =>
                            {
                                r.RelativeItem().Text("Remaining Loan Balance").SemiBold();
                                r.ConstantItem(120).AlignRight().Text($"PHP {loan.RemainingPrincipal:N2}").SemiBold();
                            });
                        });
                    }

                    col.Item().PaddingTop(4).Border(1).BorderColor(BorderHex).Padding(7).Row(r =>
                    {
                        r.RelativeItem().Text("TOTAL AMOUNT RECEIVED").SemiBold().FontColor(PrimaryHex);
                        r.ConstantItem(140).AlignRight().Text($"PHP {tx.Amount:N2}").Bold().FontSize(11.5f).FontColor(PrimaryHex);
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
        var totalScheduledInterest = schedule.Sum(s => s.InterestDue);
        var totalFinanceCharges = loan.ServiceChargeAmount + loan.OtherCharges + totalScheduledInterest;
        var docNo = await NextDocumentNoAsync("LD", clock.BusinessDate, cancellationToken);
        var generatedAt = clock.UtcNow;

        var bytes = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(26);
                page.DefaultTextStyle(x => x.FontFamily("Arial").FontSize(8.5f).FontColor("#20252B"));
                page.Header().Element(c => ComposeHeader(c, office, "RA 3765 TRUTH IN LENDING DISCLOSURE & AMORTIZATION SCHEDULE", docNo));
                page.Content().PaddingVertical(8).Column(col =>
                {
                    col.Spacing(6);
                    col.Item().Text($"Borrower: {member.FullName} ({member.MemberCode})   |   Status: {loan.Status}").SemiBold();
                    col.Item().Text($"Loan No: {loan.LoanNo}   |   PN Ref: {loan.PnRef ?? "N/A"}   |   Product: {loan.ProductCode} ({loan.InterestMethod})");
                    col.Item().Text($"Monthly Interest Rate: {(loan.MonthlyInterestRate * 100m):N2}% / month   |   Term: {loan.TermMonths} month(s)   |   Release Date: {(loan.ReleaseDate.HasValue ? loan.ReleaseDate.Value.ToString("yyyy-MM-dd") : "Pending")}   |   Maturity Date: {(loan.MaturityDate.HasValue ? loan.MaturityDate.Value.ToString("yyyy-MM-dd") : "Pending")}");
                    if (loan.CoMakers is { Count: > 0 })
                    {
                        col.Item().Text($"Co-Maker(s): {string.Join(", ", loan.CoMakers)}");
                    }
                    if (!string.IsNullOrWhiteSpace(loan.CollateralNotes))
                    {
                        col.Item().Text($"Collateral / Security: {loan.CollateralNotes}");
                    }

                    col.Item().Border(1).BorderColor(BorderHex).Padding(7).Column(box =>
                    {
                        box.Spacing(2);
                        box.Item().Text("RA 3765 Loan Proceeds & Finance Charge Summary").SemiBold().FontColor(PrimaryHex);
                        box.Item().Text($"Principal Amount Granted: PHP {loan.PrincipalAmount:N2}   |   Total Scheduled Interest: PHP {totalScheduledInterest:N2}   |   Total Finance Charges: PHP {totalFinanceCharges:N2}");
                        box.Item().Text($"Deductions — Service Charge: PHP {loan.ServiceChargeAmount:N2}   |   Savings Retention: PHP {loan.SavingsRetentionAmount:N2}   |   CBU Retention: PHP {loan.CbuRetentionAmount:N2}   |   Other Charges: PHP {loan.OtherCharges:N2}");
                        box.Item().Text($"Net Proceeds: PHP {loan.NetProceedsAmount:N2} (Released to Borrower)").Bold().FontColor(PrimaryHex);
                    });

                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(cols =>
                        {
                            cols.ConstantColumn(32);
                            cols.RelativeColumn(2);
                            cols.RelativeColumn(2);
                            cols.RelativeColumn(2);
                            cols.RelativeColumn(2);
                        });
                        table.Header(h =>
                        {
                            h.Cell().Background("#F7F7F5").Padding(3.5f).Text("#").SemiBold();
                            h.Cell().Background("#F7F7F5").Padding(3.5f).Text("Due Date").SemiBold();
                            h.Cell().Background("#F7F7F5").Padding(3.5f).AlignRight().Text("Principal").SemiBold();
                            h.Cell().Background("#F7F7F5").Padding(3.5f).AlignRight().Text("Interest").SemiBold();
                            h.Cell().Background("#F7F7F5").Padding(3.5f).AlignRight().Text("Total Due").SemiBold();
                        });
                        foreach (var row in schedule)
                        {
                            table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(3.5f).Text(row.InstallmentNo.ToString());
                            table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(3.5f).Text(row.DueDate.ToString("yyyy-MM-dd"));
                            table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(3.5f).AlignRight().Text($"PHP {row.PrincipalDue:N2}");
                            table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(3.5f).AlignRight().Text($"PHP {row.InterestDue:N2}");
                            table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(3.5f).AlignRight().Text($"PHP {(row.PrincipalDue + row.InterestDue):N2}");
                        }
                    });

                    col.Item().PaddingTop(10).Text("RA 3765 Acknowledgment: I/We acknowledge receipt of a copy of this Disclosure Statement prior to the consummation of this credit transaction and agree to the repayment schedule above.").FontSize(7.5f).FontColor(MutedHex);

                    col.Item().PaddingTop(14).Row(sig =>
                    {
                        sig.RelativeItem().Column(s =>
                        {
                            s.Item().BorderTop(0.75f).BorderColor("#20252B").PaddingTop(2).Text($"Borrower: {member.FullName}").FontSize(8).SemiBold();
                            s.Item().Text("Signature over Printed Name & Date").FontSize(7).FontColor(MutedHex);
                        });
                        sig.ConstantItem(18);
                        sig.RelativeItem().Column(s =>
                        {
                            s.Item().BorderTop(0.75f).BorderColor("#20252B").PaddingTop(2).Text("Co-Maker / Guarantor").FontSize(8).SemiBold();
                            s.Item().Text("Signature over Printed Name & Date").FontSize(7).FontColor(MutedHex);
                        });
                    });

                    col.Item().PaddingTop(14).Row(sig =>
                    {
                        sig.RelativeItem().Column(s =>
                        {
                            s.Item().BorderTop(0.75f).BorderColor("#20252B").PaddingTop(2).Text("Prepared / Verified by: Loan Officer").FontSize(8).SemiBold();
                            s.Item().Text("Signature over Printed Name").FontSize(7).FontColor(MutedHex);
                        });
                        sig.ConstantItem(18);
                        sig.RelativeItem().Column(s =>
                        {
                            s.Item().BorderTop(0.75f).BorderColor("#20252B").PaddingTop(2).Text("Approved by: Branch Head / Manager").FontSize(8).SemiBold();
                            s.Item().Text("Signature over Printed Name").FontSize(7).FontColor(MutedHex);
                        });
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
        var recentLedger = await capitalService.GetMemberLedgerAsync(memberId, 12, cancellationToken);
        var loans = await lendingService.ListLoansAsync(memberId, null, cancellationToken);
        var openTradeAr = await commercialService.GetMemberOpenTradeArAsync(memberId, cancellationToken);
        var maxPastDueDays = await lendingService.GetMemberMaxPastDueDaysAsync(memberId, clock.BusinessDate, cancellationToken);
        var openLoans = loans.Where(l => l.Status is LoanStatuses.Active or LoanStatuses.PastDue or LoanStatuses.Restructured or LoanStatuses.UnderCollection).ToList();
        var totalLoanPrincipal = openLoans.Sum(l => l.RemainingPrincipal);

        var overdueArrearsTotal = 0m;
        foreach (var openLoan in openLoans)
        {
            var sched = await lendingService.GetLoanScheduleAsync(openLoan.Id, includeSuperseded: false, cancellationToken);
            overdueArrearsTotal += sched
                .Where(i => i.DueDate < clock.BusinessDate)
                .Sum(i => Math.Max(0m, i.PrincipalDue - i.PrincipalPaid) + Math.Max(0m, i.InterestDue - i.InterestPaid) + Math.Max(0m, i.PenaltyAssessed - i.PenaltyPaid));
        }

        var docNo = await NextDocumentNoAsync("SOA", clock.BusinessDate, cancellationToken);
        var generatedAt = clock.UtcNow;

        var bytes = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(26);
                page.DefaultTextStyle(x => x.FontFamily("Arial").FontSize(8.5f).FontColor("#20252B"));
                page.Header().Element(c => ComposeHeader(c, office, "MEMBER STATEMENT OF ACCOUNT (SOA)", docNo));
                page.Content().PaddingVertical(8).Column(col =>
                {
                    col.Spacing(8);
                    col.Item().Text($"Member: {member.FullName}   |   ID: {member.MemberCode}   |   Type: {member.MembershipType}   |   Status: {member.MembershipStatus}").SemiBold();
                    col.Item().Text($"As Of Business Date: {clock.BusinessDate:yyyy-MM-dd}");
                    col.Item().Border(1).BorderColor(BorderHex).Padding(8).Column(box =>
                    {
                        box.Spacing(3);
                        box.Item().Text($"Share Capital (CBU) Balance: PHP {cbu:N2}");
                        box.Item().Text($"Member Savings Deposit Balance: PHP {savings:N2}");
                        box.Item().Text($"Active Loans Remaining Principal: PHP {totalLoanPrincipal:N2}");
                        box.Item().Text($"Open Commercial Trade AR Balance: PHP {openTradeAr:N2}");
                        box.Item().Text($"Overdue Arrears Summary: PHP {overdueArrearsTotal:N2} (Max Past Due Days: {maxPastDueDays})").SemiBold();
                    });

                    col.Item().Text("Active & Open Loan Accounts").SemiBold().FontColor(PrimaryHex);
                    if (openLoans.Count == 0)
                    {
                        col.Item().Text("No active loan accounts.").FontColor(MutedHex);
                    }
                    else
                    {
                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(cols =>
                            {
                                cols.RelativeColumn(2);
                                cols.RelativeColumn(2);
                                cols.RelativeColumn(1.8f);
                                cols.RelativeColumn(1.8f);
                                cols.RelativeColumn(1.6f);
                                cols.RelativeColumn(1.6f);
                            });
                            table.Header(h =>
                            {
                                h.Cell().Background("#F7F7F5").Padding(3).Text("Loan No.").SemiBold();
                                h.Cell().Background("#F7F7F5").Padding(3).Text("Product").SemiBold();
                                h.Cell().Background("#F7F7F5").Padding(3).AlignRight().Text("Principal").SemiBold();
                                h.Cell().Background("#F7F7F5").Padding(3).AlignRight().Text("Remaining Bal").SemiBold();
                                h.Cell().Background("#F7F7F5").Padding(3).Text("Status").SemiBold();
                                h.Cell().Background("#F7F7F5").Padding(3).Text("Maturity").SemiBold();
                            });
                            foreach (var l in openLoans)
                            {
                                table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(3).Text(l.LoanNo);
                                table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(3).Text(l.ProductCode);
                                table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(3).AlignRight().Text($"PHP {l.PrincipalAmount:N2}");
                                table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(3).AlignRight().Text($"PHP {l.RemainingPrincipal:N2}");
                                table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(3).Text(l.Status);
                                table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(3).Text(l.MaturityDate?.ToString("yyyy-MM-dd") ?? "—");
                            }
                        });
                    }

                    col.Item().Text("Recent Share Capital (CBU) & Savings Ledger Activity").SemiBold().FontColor(PrimaryHex);
                    if (recentLedger.Count == 0)
                    {
                        col.Item().Text("No capital or savings ledger entries recorded.").FontColor(MutedHex);
                    }
                    else
                    {
                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(cols =>
                            {
                                cols.RelativeColumn(1.5f);
                                cols.RelativeColumn(1.8f);
                                cols.RelativeColumn(1.2f);
                                cols.RelativeColumn(1.8f);
                                cols.RelativeColumn(1.6f);
                                cols.RelativeColumn(1.6f);
                            });
                            table.Header(h =>
                            {
                                h.Cell().Background("#F7F7F5").Padding(3).Text("Date").SemiBold();
                                h.Cell().Background("#F7F7F5").Padding(3).Text("Ref No.").SemiBold();
                                h.Cell().Background("#F7F7F5").Padding(3).Text("Account").SemiBold();
                                h.Cell().Background("#F7F7F5").Padding(3).Text("Entry Type").SemiBold();
                                h.Cell().Background("#F7F7F5").Padding(3).AlignRight().Text("Amount").SemiBold();
                                h.Cell().Background("#F7F7F5").Padding(3).AlignRight().Text("Running Bal").SemiBold();
                            });
                            foreach (var e in recentLedger)
                            {
                                table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(3).Text(e.BusinessDate.ToString("yyyy-MM-dd"));
                                table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(3).Text(e.ReferenceNo);
                                table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(3).Text(e.AccountType);
                                table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(3).Text(e.EntryType);
                                table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(3).AlignRight().Text($"PHP {e.Amount:N2}");
                                table.Cell().BorderBottom(0.5f).BorderColor(BorderHex).Padding(3).AlignRight().Text($"PHP {e.RunningBalance:N2}");
                            }
                        });
                    }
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
