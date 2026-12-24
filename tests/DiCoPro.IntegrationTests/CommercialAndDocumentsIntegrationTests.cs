using System.Net;
using System.Net.Http.Json;
using System.Text;
using DiCoPro.BuildingBlocks;
using DiCoPro.IntegrationTests.Infrastructure;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.CommercialPatronage.Contracts;
using DiCoPro.Modules.Lending.Contracts;
using DiCoPro.Modules.Membership.Contracts;
using DiCoPro.Modules.Treasury.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using UglyToad.PdfPig;
using Xunit;

namespace DiCoPro.IntegrationTests;

[Collection("Postgres")]
public sealed class CommercialAndDocumentsIntegrationTests(DisposablePostgresFixture pg)
{
    [Fact]
    public async Task PatEx005_PartialPaymentAr_SerialDeduplication_AllFiveQuestPdfsVerifiedByPdfPig_And_Immutability()
    {
        var db = await pg.CreateIsolatedDatabaseAsync("comm");
        await using var factory = TestHostFactory.Create(db);
        using var bhClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using var loClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        await bhClient.PostAsJsonAsync("/api/v1/auth/bootstrap-admin", new
        {
            username = "bh_comm",
            fullName = "Branch Head",
            password = "StrongPassword123!",
            role = CooperativeRoles.BranchHead
        });
        await bhClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "bh_comm", password = "StrongPassword123!" });

        await bhClient.PostAsJsonAsync("/api/v1/platform/users", new
        {
            username = "lo_comm",
            fullName = "Loan Officer",
            password = "LoanOfficerPassword123!",
            role = CooperativeRoles.LoanOfficer
        });
        await loClient.PostAsJsonAsync("/api/v1/auth/login", new { username = "lo_comm", password = "LoanOfficerPassword123!" });

        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostAsJsonAsync("/api/v1/policies/seed-baseline", new { boardResolutionRef = "BR-2026-001" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostAsJsonAsync("/api/v1/accounting/coa/load-preset", new { presetName = CoaPresets.CdaMc202224 })).StatusCode);
        var accounts = await (await bhClient.PostAsync("/api/v1/treasury/accounts/seed-defaults", null)).Content.ReadFromJsonAsync<List<CashBankAccountDto>>();
        var cashOnHand = accounts!.Single(a => a.AccountCode == "CASH_ON_HAND");
        Assert.Equal(HttpStatusCode.Created, (await bhClient.PostAsJsonAsync("/api/v1/treasury/receipts", new
        {
            cashBankAccountId = cashOnHand.Id,
            businessDate = "2026-07-01",
            amount = 20_000.00m,
            creditSystemRole = SystemAccountRoles.ReservesUndividedSurplus,
            counterpartyName = "Seed Fund",
            description = "Seed cash"
        })).StatusCode);

        var catalog = await (await bhClient.PostAsync("/api/v1/commercial/catalog/seed-defaults", null)).Content.ReadFromJsonAsync<List<CatalogItemDto>>();
        var cocoCoir = catalog!.Single(c => c.ItemCode == "COCO_COIR");

        var member = await (await bhClient.PostAsJsonAsync("/api/v1/members", new
        {
            memberCode = "DCP-0401",
            firstName = "Elena",
            lastName = "Bautista",
            membershipType = MembershipTypes.Regular,
            membershipStatus = MembershipStatuses.Active,
            dateJoined = "2024-02-01"
        })).Content.ReadFromJsonAsync<MemberSummaryDto>();

        // 1. Workbook Golden Regression PAT-EX-005: 10 sacks Coco Coir @ ₱70 = ₱700, paid ₱300 -> balance_due = ₱400!
        var saleResp = await bhClient.PostAsJsonAsync("/api/v1/commercial/invoices", new
        {
            memberId = member!.Id,
            itemId = cocoCoir.Id,
            businessDate = "2026-07-05",
            quantity = 10.0m,
            amountPaid = 300.00m,
            cashBankAccountId = cashOnHand.Id,
            orSiRef = "OR-PAT-005"
        });
        Assert.Equal(HttpStatusCode.Created, saleResp.StatusCode);
        var invoice = await saleResp.Content.ReadFromJsonAsync<PatronageInvoiceDto>();
        Assert.Equal(700.00m, invoice!.TotalAmount);
        Assert.Equal(300.00m, invoice.AmountPaid);
        Assert.Equal(400.00m, invoice.BalanceDue);
        Assert.Equal("PARTIALLY_PAID", invoice.PaymentStatus);

        // Duplicate physical BIR OR rejected (409 Conflict)!
        var dupOrResp = await bhClient.PostAsJsonAsync("/api/v1/commercial/invoices", new
        {
            memberId = member.Id,
            itemId = cocoCoir.Id,
            businessDate = "2026-07-05",
            quantity = 1.0m,
            amountPaid = 70.00m,
            cashBankAccountId = cashOnHand.Id,
            orSiRef = "OR-PAT-005"
        });
        Assert.Equal(HttpStatusCode.Conflict, dupOrResp.StatusCode);

        // Verify Trade AR subledger == GL Trade AR == ₱400.00 (0.00 variance!)
        var parityMid = await bhClient.GetFromJsonAsync<FullParityReportDto>("/api/v1/accounting/parity");
        var arCheckMid = parityMid!.Checks.Single(c => c.SystemAccountRole == SystemAccountRoles.TradeAccountsReceivable);
        Assert.Equal(400.00m, arCheckMid.SubledgerBalance);
        Assert.Equal(400.00m, arCheckMid.GlBalance);
        Assert.True(arCheckMid.IsReconciled);

        // Settle remaining ₱400.00 -> invoice becomes PAID, Trade AR == 0.00
        var settleResp = await bhClient.PostAsJsonAsync($"/api/v1/commercial/invoices/{invoice.Id}/settle", new
        {
            cashBankAccountId = cashOnHand.Id,
            businessDate = "2026-07-10",
            amount = 400.00m,
            orRef = "OR-PAT-005-SETTLE"
        });
        Assert.Equal(HttpStatusCode.Created, settleResp.StatusCode);

        var parityAfter = await bhClient.GetFromJsonAsync<FullParityReportDto>("/api/v1/accounting/parity");
        Assert.True(parityAfter!.TrialBalanceBalanced);
        Assert.True(parityAfter.AllSubledgersReconciled);
        Assert.Equal(0.00m, parityAfter.Checks.Single(c => c.SystemAccountRole == SystemAccountRoles.TradeAccountsReceivable).SubledgerBalance);

        // Release a ₱10,000 loan so Loan Disclosure PDF & Member SOA PDF have live persisted figures
        var applied = await (await loClient.PostAsJsonAsync("/api/v1/loans", new
        {
            memberId = member.Id,
            productCode = "REGULAR_LOAN",
            principalAmount = 10_000.00m,
            purpose = "Copra drying",
            applicationDate = "2026-07-01"
        })).Content.ReadFromJsonAsync<LoanDto>();
        Assert.Equal(HttpStatusCode.OK, (await bhClient.PostAsync($"/api/v1/loans/{applied!.Id}/approve", null)).StatusCode);
        var released = await (await bhClient.PostAsJsonAsync($"/api/v1/loans/{applied.Id}/release", new
        {
            cashBankAccountId = cashOnHand.Id,
            releaseDate = "2026-07-01",
            cvRef = "CV-PDF-001"
        })).Content.ReadFromJsonAsync<LoanDto>();

        // 2. Real Rendered PDF Verification via UglyToad.PdfPig across ALL 5 official cooperative PDF templates!
        var slipBytes = await (await bhClient.PostAsJsonAsync("/api/v1/documents/payment-slip.pdf", new
        {
            memberId = member.Id,
            payorName = member.FullName,
            memberCode = member.MemberCode,
            businessDate = "2026-07-10",
            paymentCategory = "Commercial Trade AR Settlement",
            amount = 400.00m,
            physicalOrRef = "OR-PAT-005-SETTLE",
            internalReferenceNo = invoice.InvoiceNo
        })).Content.ReadAsByteArrayAsync();
        var slipText = ExtractPdfText(slipBytes);
        Assert.Contains("Bautista", slipText);
        Assert.Contains("OR-PAT-005-SETTLE", slipText);
        Assert.Contains("PHP 400.00", slipText);
        Assert.Contains("RA 10173", slipText);

        var cvBytes = await (await bhClient.PostAsJsonAsync("/api/v1/documents/cash-voucher.pdf", new
        {
            payeeName = member.FullName,
            businessDate = "2026-07-01",
            amount = 9_650.00m,
            description = $"Net proceeds release for {released!.LoanNo}",
            physicalCvRef = "CV-PDF-001"
        })).Content.ReadAsByteArrayAsync();
        var cvText = ExtractPdfText(cvBytes);
        Assert.Contains("CV-PDF-001", cvText);
        Assert.Contains("PHP 9,650.00", cvText);

        var loanPdfBytes = await bhClient.GetByteArrayAsync($"/api/v1/documents/loans/{released.Id}/disclosure.pdf");
        var loanPdfText = ExtractPdfText(loanPdfBytes);
        Assert.Contains(released.LoanNo, loanPdfText);
        Assert.Contains("DCP-0401", loanPdfText);
        Assert.Contains("PHP 10,000.00", loanPdfText);
        Assert.Contains("PHP 9,650.00", loanPdfText);

        var soaBytes = await bhClient.GetByteArrayAsync($"/api/v1/documents/members/{member.Id}/soa.pdf");
        var soaText = ExtractPdfText(soaBytes);
        Assert.Contains("DCP-0401", soaText);
        Assert.Contains("PHP 50.00", soaText); // Savings retention credited on loan release!
        Assert.Contains("PHP 10,000.00", soaText); // Active loan remaining principal!

        var tbBytes = await bhClient.GetByteArrayAsync("/api/v1/documents/trial-balance.pdf");
        var tbText = ExtractPdfText(tbBytes);
        Assert.Contains("TRIAL BALANCE", tbText);
        Assert.Contains("Diff: PHP 0.00", tbText);

        // 3. DB-enforced append-only immutability on patronage_ar_settlements and serial_registry
        await using var appConn = new NpgsqlConnection(db.AppConnectionString);
        await appConn.OpenAsync();
        await using var delAr = appConn.CreateCommand();
        delAr.CommandText = "DELETE FROM commercial.patronage_ar_settlements;";
        Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => delAr.ExecuteNonQueryAsync())).SqlState);

        await using var delSer = appConn.CreateCommand();
        delSer.CommandText = "DELETE FROM documents.serial_registry;";
        Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => delSer.ExecuteNonQueryAsync())).SqlState);
    }

    private static string ExtractPdfText(byte[] pdfBytes)
    {
        Assert.True(pdfBytes.Length > 500, "Generated PDF must contain real rendered bytes.");
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdfBytes, 0, 5));
        using var pdf = PdfDocument.Open(pdfBytes);
        return string.Join("\n", pdf.GetPages().Select(p => p.Text)).Normalize(NormalizationForm.FormKC);
    }
}
