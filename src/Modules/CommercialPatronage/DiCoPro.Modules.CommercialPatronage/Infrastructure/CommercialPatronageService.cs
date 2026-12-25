using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AccountingGl.Contracts;
using DiCoPro.Modules.AuditPrivacy.Contracts;
using DiCoPro.Modules.CommercialPatronage.Contracts;
using DiCoPro.Modules.Documents.Contracts;
using DiCoPro.Modules.Lending.Contracts;
using DiCoPro.Modules.Membership.Contracts;
using DiCoPro.Modules.PlatformTenancy.Contracts;
using DiCoPro.Modules.PolicyRules.Contracts;
using DiCoPro.Modules.Treasury.Contracts;
using Npgsql;
using NpgsqlTypes;

namespace DiCoPro.Modules.CommercialPatronage.Infrastructure;

public sealed class CommercialPatronageService(
    IUnitOfWork unitOfWork,
    IBusinessClock clock,
    IActorContext actorContext,
    IPlatformTenancyService tenancyService,
    IPolicyRulesService policyService,
    IMembershipService membershipService,
    ITreasuryService treasuryService,
    IAccountingGlService accountingGl,
    ILendingService lendingService,
    IPhysicalSerialRegistryService serialRegistry,
    IAuditPrivacyService auditService) : ICommercialPatronageService, ISubledgerParityProvider
{
    public async Task<IReadOnlyList<CatalogItemDto>> SeedDefaultCatalogAsync(CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SalesClerk, CooperativeRoles.SystemAdmin);
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            (string Code, string Name, string Cat, string Uom, decimal Price, string GlRole)[] defaults =
            [
                ("BUKID_RICE", "Bukid Rice", "PRODUCT", "sack", 2_250.00m, SystemAccountRoles.ProductSales),
                ("COCO_PEAT", "Coco Peat", "PRODUCT", "sack", 85.00m, SystemAccountRoles.ProductSales),
                ("COCO_COIR", "Coco Coir", "PRODUCT", "sack", 70.00m, SystemAccountRoles.ProductSales),
                ("TRUCKING_SVC", "Trucking Services", "SERVICE", "trip", 1_500.00m, SystemAccountRoles.ServiceIncome)
            ];

            foreach (var d in defaults)
            {
                await using var cmd = unitOfWork.Connection.CreateCommand();
                cmd.Transaction = unitOfWork.CurrentTransaction;
                cmd.CommandText = """
                    INSERT INTO commercial.catalog_items
                        (id, item_code, item_name, item_category, unit_of_measure, default_unit_price, revenue_system_role, is_active, allow_price_override)
                    VALUES
                        (@id, @code, @name, @cat, @uom, @price, @role, TRUE, @apo)
                    ON CONFLICT (item_code) DO NOTHING;
                    """;
                cmd.Parameters.AddWithValue("id", Guid.NewGuid());
                cmd.Parameters.AddWithValue("code", d.Code);
                cmd.Parameters.AddWithValue("name", d.Name);
                cmd.Parameters.AddWithValue("cat", d.Cat);
                cmd.Parameters.AddWithValue("uom", d.Uom);
                cmd.Parameters.AddWithValue("price", d.Price);
                cmd.Parameters.AddWithValue("role", d.GlRole);
                cmd.Parameters.AddWithValue("apo", d.Cat == "SERVICE");
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await unitOfWork.CommitAsync(cancellationToken);
            return await ListCatalogItemsAsync(cancellationToken);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<CatalogItemDto> CreateCatalogItemAsync(
        string itemCode,
        string itemName,
        string category,
        string uom,
        decimal unitPrice,
        CancellationToken cancellationToken,
        bool? allowPriceOverride = null)
    {
        actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        var cat = category.Trim().ToUpperInvariant();
        if (cat is not ("PRODUCT" or "SERVICE"))
        {
            throw new DomainRuleException("INVALID_ITEM_CATEGORY", "Category must be PRODUCT or SERVICE.");
        }

        var glRole = cat == "SERVICE" ? SystemAccountRoles.ServiceIncome : SystemAccountRoles.ProductSales;
        var price = Money.Php(unitPrice).Amount;
        var apo = allowPriceOverride ?? (cat == "SERVICE");
        var id = Guid.NewGuid();

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await using var cmd = unitOfWork.Connection.CreateCommand();
            cmd.Transaction = unitOfWork.CurrentTransaction;
            cmd.CommandText = """
                INSERT INTO commercial.catalog_items
                    (id, item_code, item_name, item_category, unit_of_measure, default_unit_price, revenue_system_role, is_active, allow_price_override)
                VALUES
                    (@id, @code, @name, @cat, @uom, @price, @role, TRUE, @apo);
                """;
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("code", itemCode.Trim().ToUpperInvariant());
            cmd.Parameters.AddWithValue("name", itemName.Trim());
            cmd.Parameters.AddWithValue("cat", cat);
            cmd.Parameters.AddWithValue("uom", uom.Trim());
            cmd.Parameters.AddWithValue("price", price);
            cmd.Parameters.AddWithValue("role", glRole);
            cmd.Parameters.AddWithValue("apo", apo);
            await cmd.ExecuteNonQueryAsync(cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return new CatalogItemDto(id, itemCode.Trim().ToUpperInvariant(), itemName.Trim(), cat, uom.Trim(), price, glRole, true, apo);
        }
        catch (PostgresException ex) when (ex.SqlState == "23505")
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw new ConflictOperationException("DUPLICATE_ITEM_CODE", $"Catalog item code '{itemCode}' already exists.");
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<CatalogItemDto> UpdateCatalogItemAsync(
        Guid itemId,
        string itemName,
        string uom,
        decimal unitPrice,
        bool isActive,
        bool allowPriceOverride,
        CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        if (string.IsNullOrWhiteSpace(itemName) || string.IsNullOrWhiteSpace(uom))
        {
            throw new DomainRuleException("INVALID_CATALOG_ITEM", "Item name and unit of measure are required.");
        }

        var price = Money.Php(unitPrice).Amount;
        if (price < 0m)
        {
            throw new DomainRuleException("INVALID_PRICE", "Default unit price cannot be negative.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            CatalogItemDto existing;
            await using (var selCmd = unitOfWork.Connection.CreateCommand())
            {
                selCmd.Transaction = unitOfWork.CurrentTransaction;
                selCmd.CommandText = """
                    SELECT id, item_code, item_name, item_category, unit_of_measure, default_unit_price, revenue_system_role, is_active, allow_price_override
                    FROM commercial.catalog_items
                    WHERE id = @id
                    FOR UPDATE;
                    """;
                selCmd.Parameters.AddWithValue("id", itemId);
                await using var r = await selCmd.ExecuteReaderAsync(cancellationToken);
                if (!await r.ReadAsync(cancellationToken))
                {
                    throw new NotFoundDomainException($"Catalog item '{itemId}' was not found.");
                }

                existing = new CatalogItemDto(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetDecimal(5), r.GetString(6), r.GetBoolean(7), r.GetBoolean(8));
            }

            await using (var updCmd = unitOfWork.Connection.CreateCommand())
            {
                updCmd.Transaction = unitOfWork.CurrentTransaction;
                updCmd.CommandText = """
                    UPDATE commercial.catalog_items
                    SET item_name = @name,
                        unit_of_measure = @uom,
                        default_unit_price = @price,
                        is_active = @active,
                        allow_price_override = @apo
                    WHERE id = @id;
                    """;
                updCmd.Parameters.AddWithValue("name", itemName.Trim());
                updCmd.Parameters.AddWithValue("uom", uom.Trim());
                updCmd.Parameters.AddWithValue("price", price);
                updCmd.Parameters.AddWithValue("active", isActive);
                updCmd.Parameters.AddWithValue("apo", allowPriceOverride);
                updCmd.Parameters.AddWithValue("id", itemId);
                await updCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            var updated = existing with
            {
                ItemName = itemName.Trim(),
                UnitOfMeasure = uom.Trim(),
                DefaultUnitPrice = price,
                IsActive = isActive,
                AllowPriceOverride = allowPriceOverride
            };

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "CommercialPatronage",
                "UpdateCatalogItem",
                "CatalogItem",
                itemId.ToString(),
                $"Updated catalog item {existing.ItemCode}: Price {existing.DefaultUnitPrice:N2} -> {price:N2}, Active {existing.IsActive} -> {isActive}, AllowOverride {existing.AllowPriceOverride} -> {allowPriceOverride}.",
                BeforeState: existing,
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

    public async Task<IReadOnlyList<CatalogItemDto>> ListCatalogItemsAsync(CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = "SELECT id, item_code, item_name, item_category, unit_of_measure, default_unit_price, revenue_system_role, is_active, allow_price_override FROM commercial.catalog_items ORDER BY item_name;";
        var list = new List<CatalogItemDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new CatalogItemDto(
                reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetString(4), reader.GetDecimal(5), reader.GetString(6), reader.GetBoolean(7), reader.GetBoolean(8)));
        }

        return list;
    }

    public async Task<PatronageInvoiceDto> CreateSaleInvoiceAsync(
        Guid? memberId,
        string? buyerName,
        Guid itemId,
        DateOnly businessDate,
        decimal quantity,
        decimal? unitPriceOverride,
        decimal amountPaid,
        Guid? cashBankAccountId,
        string? orSiRef,
        CancellationToken cancellationToken,
        string? description = null,
        string? remarks = null)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.SalesClerk, CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        await tenancyService.RequireModuleEnabledAsync("CommercialPatronage", cancellationToken);
        if (quantity <= 0m)
        {
            throw new DomainRuleException("INVALID_QUANTITY", "Sale quantity must be positive.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            CatalogItemDto item;
            await using (var itemCmd = unitOfWork.Connection.CreateCommand())
            {
                itemCmd.Transaction = unitOfWork.CurrentTransaction;
                itemCmd.CommandText = "SELECT id, item_code, item_name, item_category, unit_of_measure, default_unit_price, revenue_system_role, is_active, allow_price_override FROM commercial.catalog_items WHERE id = @id;";
                itemCmd.Parameters.AddWithValue("id", itemId);
                await using var r = await itemCmd.ExecuteReaderAsync(cancellationToken);
                if (!await r.ReadAsync(cancellationToken))
                    throw new NotFoundDomainException($"Catalog item '{itemId}' was not found.");
                item = new CatalogItemDto(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetDecimal(5), r.GetString(6), r.GetBoolean(7), r.GetBoolean(8));
            }

            if (!item.IsActive)
            {
                throw new DomainRuleException("INACTIVE_CATALOG_ITEM", $"Catalog item '{item.ItemName}' is inactive and cannot be billed.");
            }

            if (unitPriceOverride.HasValue &&
                Money.Php(unitPriceOverride.Value).Amount != item.DefaultUnitPrice &&
                !item.AllowPriceOverride)
            {
                throw new DomainRuleException("PRICE_OVERRIDE_NOT_ALLOWED", $"Unit price override is not permitted on catalog item '{item.ItemName}'.");
            }

            string resolvedBuyer;
            if (memberId.HasValue)
            {
                var member = await membershipService.GetMemberSummaryByIdAsync(memberId.Value, cancellationToken);
                resolvedBuyer = $"{member.FullName} ({member.MemberCode})";
            }
            else if (!string.IsNullOrWhiteSpace(buyerName))
            {
                resolvedBuyer = buyerName.Trim();
            }
            else
            {
                throw new DomainRuleException("BUYER_REQUIRED", "Specify either a MemberId or walk-in BuyerName.");
            }

            var unitPrice = Money.Php(unitPriceOverride ?? item.DefaultUnitPrice).Amount;
            var totalAmount = Money.Php(quantity * unitPrice).Amount;
            var paid = Money.Php(amountPaid).Amount;
            if (paid < 0m || paid > totalAmount)
            {
                throw new DomainRuleException("INVALID_PAID_AMOUNT", $"Amount paid ({paid:N2}) must be between 0.00 and invoice total ({totalAmount:N2}).");
            }

            var balanceDue = totalAmount - paid;
            if (memberId.HasValue && balanceDue > 0m)
            {
                var toggles = await policyService.GetOperatingTogglesAsync(cancellationToken);
                if (toggles.MaxMemberTradeArLimit > 0m)
                {
                    var currentOpenAr = await GetMemberOpenTradeArAsync(memberId.Value, cancellationToken);
                    if (currentOpenAr + balanceDue > toggles.MaxMemberTradeArLimit)
                    {
                        throw new DomainRuleException(
                            "TRADE_AR_LIMIT_EXCEEDED",
                            $"Member Trade AR limit ({toggles.MaxMemberTradeArLimit:N2}) exceeded: existing open AR {currentOpenAr:N2} + new AR {balanceDue:N2} = {currentOpenAr + balanceDue:N2}.");
                    }
                }
            }
            var paymentStatus = balanceDue == 0m ? "PAID" : (paid > 0m ? "PARTIALLY_PAID" : "UNPAID");

            CashBankAccountDto? treasuryAcct = null;
            if (paid > 0m)
            {
                if (!cashBankAccountId.HasValue)
                    throw new DomainRuleException("CASH_ACCOUNT_REQUIRED", "Cash/Bank account is required when amount paid > 0.");
                treasuryAcct = await treasuryService.GetAccountByIdAsync(cashBankAccountId.Value, cancellationToken);
            }

            var invoiceId = Guid.NewGuid();
            var invoiceNo = await NextInvoiceNoAsync(businessDate, cancellationToken);

            if (!string.IsNullOrWhiteSpace(orSiRef))
            {
                await serialRegistry.RegisterPhysicalSerialInActiveTxAsync(
                    PhysicalSerialTypes.BirOr, orSiRef, "CommercialPatronage", invoiceId.ToString(), cancellationToken);
            }

            var journalLines = new List<JournalLineInput>();
            if (paid > 0m)
            {
                journalLines.Add(new JournalLineInput(treasuryAcct!.GlAccountId, null, paid, 0m, MemberId: memberId, Memo: $"Cash portion {invoiceNo}"));
            }

            if (balanceDue > 0m)
            {
                journalLines.Add(new JournalLineInput(null, SystemAccountRoles.TradeAccountsReceivable, balanceDue, 0m, MemberId: memberId, Memo: $"Trade AR portion {invoiceNo}"));
            }

            journalLines.Add(new JournalLineInput(null, item.RevenueSystemRole, 0m, totalAmount, MemberId: memberId, Memo: $"{item.ItemName} sale {invoiceNo}"));

            var eventId = $"SALE-{invoiceId}";
            var jv = await accountingGl.PostOperationalEntryInActiveTxAsync(new PostJournalCommand(
                businessDate,
                $"Commercial sale {invoiceNo}: {quantity:G29} {item.UnitOfMeasure} {item.ItemName} to {resolvedBuyer}",
                "CommercialPatronage",
                "CommercialSale",
                eventId,
                journalLines), cancellationToken);

            if (paid > 0m)
            {
                await treasuryService.RecordMovementInActiveTxAsync(new RecordTreasuryMovementCommand(
                    treasuryAcct!.Id, businessDate, "RECEIPT", paid, resolvedBuyer,
                    "CommercialPatronage", eventId, MemberId: memberId, OrCvRef: orSiRef ?? invoiceNo, JournalEntryId: jv.Id), cancellationToken);
            }

            var now = clock.UtcNow;
            await using (var insCmd = unitOfWork.Connection.CreateCommand())
            {
                insCmd.Transaction = unitOfWork.CurrentTransaction;
                insCmd.CommandText = """
                    INSERT INTO commercial.patronage_invoices
                        (id, invoice_no, member_id, buyer_name, item_id, item_name, business_date,
                         quantity, unit_price, total_amount, amount_paid, balance_due, payment_status,
                         or_si_ref, description, remarks, journal_entry_id, recorded_by_user_id, recorded_at_utc)
                    VALUES
                        (@id, @ino, @mid, @buyer, @iid, @iname, @bdate,
                         @qty, @up, @tot, @paid, @bal, @pst,
                         @orref, @desc, @rem, @jeid, @uid, @now);
                    """;
                insCmd.Parameters.AddWithValue("id", invoiceId);
                insCmd.Parameters.AddWithValue("ino", invoiceNo);
                insCmd.Parameters.AddWithValue("mid", (object?)memberId ?? DBNull.Value);
                insCmd.Parameters.AddWithValue("buyer", resolvedBuyer);
                insCmd.Parameters.AddWithValue("iid", item.Id);
                insCmd.Parameters.AddWithValue("iname", item.ItemName);
                insCmd.Parameters.AddWithValue("bdate", businessDate);
                insCmd.Parameters.AddWithValue("qty", quantity);
                insCmd.Parameters.AddWithValue("up", unitPrice);
                insCmd.Parameters.AddWithValue("tot", totalAmount);
                insCmd.Parameters.AddWithValue("paid", paid);
                insCmd.Parameters.AddWithValue("bal", balanceDue);
                insCmd.Parameters.AddWithValue("pst", paymentStatus);
                insCmd.Parameters.AddWithValue("orref", (object?)orSiRef?.Trim() ?? DBNull.Value);
                insCmd.Parameters.AddWithValue("desc", (object?)description?.Trim() ?? DBNull.Value);
                insCmd.Parameters.AddWithValue("rem", (object?)remarks?.Trim() ?? DBNull.Value);
                insCmd.Parameters.AddWithValue("jeid", jv.Id);
                insCmd.Parameters.AddWithValue("uid", actor.UserId);
                insCmd.Parameters.AddWithValue("now", now);
                await insCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "CommercialPatronage",
                "CreateSaleInvoice",
                "PatronageInvoice",
                invoiceId.ToString(),
                $"Created invoice {invoiceNo}: {item.ItemName} x {quantity:G29} = {totalAmount:N2} (Paid {paid:N2}, Trade AR {balanceDue:N2}, Status {paymentStatus}, JV {jv.VoucherNo}).",
                ReferenceNo: orSiRef ?? invoiceNo), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return new PatronageInvoiceDto(
                invoiceId, invoiceNo, memberId, resolvedBuyer, item.Id, item.ItemName, businessDate,
                quantity, unitPrice, totalAmount, paid, balanceDue, paymentStatus, orSiRef?.Trim(), jv.Id, now,
                description?.Trim(), remarks?.Trim());
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<ArSettlementDto> SettleInvoiceArAsync(
        Guid invoiceId,
        Guid cashBankAccountId,
        DateOnly businessDate,
        decimal amount,
        string? orRef,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.Cashier, CooperativeRoles.SalesClerk, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        var amt = Money.Php(amount).Amount;
        if (amt <= 0m)
        {
            throw new DomainRuleException("INVALID_SETTLEMENT_AMOUNT", "AR settlement amount must be positive.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            PatronageInvoiceDto inv;
            await using (var lockCmd = unitOfWork.Connection.CreateCommand())
            {
                lockCmd.Transaction = unitOfWork.CurrentTransaction;
                lockCmd.CommandText = """
                    SELECT id, invoice_no, member_id, buyer_name, item_id, item_name, business_date,
                           quantity, unit_price, total_amount, amount_paid, balance_due, payment_status,
                           or_si_ref, journal_entry_id, recorded_at_utc, description, remarks
                    FROM commercial.patronage_invoices
                    WHERE id = @id
                    FOR UPDATE;
                    """;
                lockCmd.Parameters.AddWithValue("id", invoiceId);
                await using var r = await lockCmd.ExecuteReaderAsync(cancellationToken);
                if (!await r.ReadAsync(cancellationToken))
                    throw new NotFoundDomainException($"Invoice '{invoiceId}' was not found.");
                inv = ReadInvoice(r);
            }

            if (inv.PaymentStatus is "PAID" or "VOIDED" || inv.BalanceDue <= 0m)
            {
                throw new DomainRuleException("INVOICE_ALREADY_SETTLED", $"Invoice '{inv.InvoiceNo}' has no remaining AR balance.");
            }

            if (amt > inv.BalanceDue)
            {
                throw new DomainRuleException("OVERPAYMENT_NOT_ALLOWED", $"Settlement amount {amt:N2} exceeds remaining balance {inv.BalanceDue:N2}.");
            }

            var treasuryAcct = await treasuryService.GetAccountByIdAsync(cashBankAccountId, cancellationToken);
            var settlementId = Guid.NewGuid();
            var refNo = await NextArSettlementNoAsync(businessDate, cancellationToken);

            if (!string.IsNullOrWhiteSpace(orRef))
            {
                await serialRegistry.RegisterPhysicalSerialInActiveTxAsync(
                    PhysicalSerialTypes.BirOr, orRef, "CommercialPatronage", settlementId.ToString(), cancellationToken);
            }

            var eventId = $"AR-{settlementId}";
            var jv = await accountingGl.PostOperationalEntryInActiveTxAsync(new PostJournalCommand(
                businessDate,
                $"Trade AR settlement {refNo} for {inv.InvoiceNo} ({inv.BuyerName})",
                "CommercialPatronage",
                "TradeArSettlement",
                eventId,
                [
                    new JournalLineInput(treasuryAcct.GlAccountId, null, amt, 0m, MemberId: inv.MemberId, Memo: $"AR receipt {inv.InvoiceNo}"),
                    new JournalLineInput(null, SystemAccountRoles.TradeAccountsReceivable, 0m, amt, MemberId: inv.MemberId, Memo: $"Clear Trade AR {inv.InvoiceNo}")
                ]), cancellationToken);

            await treasuryService.RecordMovementInActiveTxAsync(new RecordTreasuryMovementCommand(
                cashBankAccountId, businessDate, "RECEIPT", amt, inv.BuyerName,
                "CommercialPatronage", eventId, MemberId: inv.MemberId, OrCvRef: orRef ?? refNo, JournalEntryId: jv.Id), cancellationToken);

            var newPaid = inv.AmountPaid + amt;
            var newBalance = inv.TotalAmount - newPaid;
            var newStatus = newBalance == 0m ? "PAID" : "PARTIALLY_PAID";
            var now = clock.UtcNow;

            await using (var updInv = unitOfWork.Connection.CreateCommand())
            {
                updInv.Transaction = unitOfWork.CurrentTransaction;
                updInv.CommandText = "UPDATE commercial.patronage_invoices SET amount_paid = @paid, balance_due = @bal, payment_status = @st WHERE id = @id;";
                updInv.Parameters.AddWithValue("paid", newPaid);
                updInv.Parameters.AddWithValue("bal", newBalance);
                updInv.Parameters.AddWithValue("st", newStatus);
                updInv.Parameters.AddWithValue("id", inv.Id);
                await updInv.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var insSet = unitOfWork.Connection.CreateCommand())
            {
                insSet.Transaction = unitOfWork.CurrentTransaction;
                insSet.CommandText = """
                    INSERT INTO commercial.patronage_ar_settlements
                        (id, reference_no, invoice_id, cash_bank_account_id, business_date, amount, or_ref, journal_entry_id, recorded_by_user_id, recorded_at_utc)
                    VALUES
                        (@id, @refno, @iid, @cbid, @bdate, @amt, @orref, @jeid, @uid, @now);
                    """;
                insSet.Parameters.AddWithValue("id", settlementId);
                insSet.Parameters.AddWithValue("refno", refNo);
                insSet.Parameters.AddWithValue("iid", inv.Id);
                insSet.Parameters.AddWithValue("cbid", cashBankAccountId);
                insSet.Parameters.AddWithValue("bdate", businessDate);
                insSet.Parameters.AddWithValue("amt", amt);
                insSet.Parameters.AddWithValue("orref", (object?)orRef?.Trim() ?? DBNull.Value);
                insSet.Parameters.AddWithValue("jeid", jv.Id);
                insSet.Parameters.AddWithValue("uid", actor.UserId);
                insSet.Parameters.AddWithValue("now", now);
                await insSet.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "CommercialPatronage",
                "SettleTradeAr",
                "ArSettlement",
                settlementId.ToString(),
                $"Settled {amt:N2} on {inv.InvoiceNo} (New Balance: {newBalance:N2}, Status: {newStatus}, JV {jv.VoucherNo}).",
                ReferenceNo: orRef ?? refNo), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return new ArSettlementDto(settlementId, refNo, inv.Id, cashBankAccountId, businessDate, amt, orRef?.Trim(), jv.Id, now);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<IReadOnlyList<PatronageInvoiceDto>> ListInvoicesAsync(Guid? memberId, string? paymentStatus, CancellationToken cancellationToken)
    {
        var (items, _) = await ListInvoicesPagedAsync(memberId, paymentStatus, search: null, page: 1, pageSize: 200, cancellationToken);
        return items;
    }

    public async Task<(IReadOnlyList<PatronageInvoiceDto> Items, int TotalCount)> ListInvoicesPagedAsync(
        Guid? memberId,
        string? paymentStatus,
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);

        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 1000);
        var offset = (safePage - 1) * safeSize;
        var st = string.IsNullOrWhiteSpace(paymentStatus) ? null : paymentStatus.Trim().ToUpperInvariant();
        var s = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        var likeVal = s is null ? null : $"%{s}%";

        int totalCount;
        await using (var countCmd = unitOfWork.Connection.CreateCommand())
        {
            countCmd.Transaction = unitOfWork.CurrentTransaction;
            countCmd.CommandText = """
                SELECT COUNT(*)
                FROM commercial.patronage_invoices
                WHERE (@mid IS NULL OR member_id = @mid)
                  AND (@st IS NULL OR payment_status = @st)
                  AND (@search IS NULL OR invoice_no ILIKE @like OR buyer_name ILIKE @like OR item_name ILIKE @like);
                """;
            countCmd.Parameters.Add(new NpgsqlParameter("mid", NpgsqlDbType.Uuid) { Value = (object?)memberId ?? DBNull.Value });
            countCmd.Parameters.Add(new NpgsqlParameter("st", NpgsqlDbType.Text) { Value = (object?)st ?? DBNull.Value });
            countCmd.Parameters.Add(new NpgsqlParameter("search", NpgsqlDbType.Text) { Value = (object?)s ?? DBNull.Value });
            countCmd.Parameters.Add(new NpgsqlParameter("like", NpgsqlDbType.Text) { Value = (object?)likeVal ?? DBNull.Value });
            totalCount = Convert.ToInt32(await countCmd.ExecuteScalarAsync(cancellationToken));
        }

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, invoice_no, member_id, buyer_name, item_id, item_name, business_date,
                   quantity, unit_price, total_amount, amount_paid, balance_due, payment_status,
                   or_si_ref, journal_entry_id, recorded_at_utc, description, remarks
            FROM commercial.patronage_invoices
            WHERE (@mid IS NULL OR member_id = @mid)
              AND (@st IS NULL OR payment_status = @st)
              AND (@search IS NULL OR invoice_no ILIKE @like OR buyer_name ILIKE @like OR item_name ILIKE @like)
            ORDER BY recorded_at_utc DESC
            LIMIT @lim OFFSET @off;
            """;
        cmd.Parameters.Add(new NpgsqlParameter("mid", NpgsqlDbType.Uuid) { Value = (object?)memberId ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("st", NpgsqlDbType.Text) { Value = (object?)st ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("search", NpgsqlDbType.Text) { Value = (object?)s ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("like", NpgsqlDbType.Text) { Value = (object?)likeVal ?? DBNull.Value });
        cmd.Parameters.AddWithValue("lim", safeSize);
        cmd.Parameters.AddWithValue("off", offset);

        var list = new List<PatronageInvoiceDto>();
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await r.ReadAsync(cancellationToken))
        {
            list.Add(ReadInvoice(r));
        }

        return (list, totalCount);
    }

    public async Task<CommercialDashboardStatsDto> GetDashboardStatsAsync(CancellationToken cancellationToken)
    {
        actorContext.RequireRole(
            CooperativeRoles.SalesClerk, CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper,
            CooperativeRoles.BranchHead, CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT COUNT(*), COALESCE(SUM(balance_due), 0)
            FROM commercial.patronage_invoices
            WHERE payment_status IN ('UNPAID', 'PARTIALLY_PAID');
            """;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
        await r.ReadAsync(cancellationToken);
        return new CommercialDashboardStatsDto(r.GetInt32(0), r.GetDecimal(1));
    }

    public async Task<InvoiceVoidRequestDto> RequestInvoiceVoidAsync(Guid invoiceId, DateOnly businessDate, string reason, CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.SalesClerk, CooperativeRoles.Cashier, CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        await tenancyService.RequireModuleEnabledAsync("CommercialPatronage", cancellationToken);
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 4)
        {
            throw new DomainRuleException("VOID_REASON_REQUIRED", "A documented void reason (min 4 characters) is required.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            PatronageInvoiceDto inv;
            await using (var lockCmd = unitOfWork.Connection.CreateCommand())
            {
                lockCmd.Transaction = unitOfWork.CurrentTransaction;
                lockCmd.CommandText = """
                    SELECT id, invoice_no, member_id, buyer_name, item_id, item_name, business_date,
                           quantity, unit_price, total_amount, amount_paid, balance_due, payment_status,
                           or_si_ref, journal_entry_id, recorded_at_utc, description, remarks
                    FROM commercial.patronage_invoices
                    WHERE id = @id
                    FOR UPDATE;
                    """;
                lockCmd.Parameters.AddWithValue("id", invoiceId);
                await using var r = await lockCmd.ExecuteReaderAsync(cancellationToken);
                if (!await r.ReadAsync(cancellationToken))
                    throw new NotFoundDomainException($"Invoice '{invoiceId}' was not found.");
                inv = ReadInvoice(r);
            }

            _ = await EnsureInvoiceVoidEligibleInActiveTxAsync(inv, cancellationToken);

            var reqId = Guid.NewGuid();
            var now = clock.UtcNow;
            try
            {
                await using var ins = unitOfWork.Connection.CreateCommand();
                ins.Transaction = unitOfWork.CurrentTransaction;
                ins.CommandText = """
                    INSERT INTO commercial.invoice_void_requests
                        (id, invoice_id, business_date, reason, status, prepared_by_user_id, created_at_utc)
                    VALUES
                        (@id, @iid, @bdate, @reason, 'PENDING_APPROVAL', @prep, @now);
                    """;
                ins.Parameters.AddWithValue("id", reqId);
                ins.Parameters.AddWithValue("iid", inv.Id);
                ins.Parameters.AddWithValue("bdate", businessDate);
                ins.Parameters.AddWithValue("reason", reason.Trim());
                ins.Parameters.AddWithValue("prep", actor.UserId);
                ins.Parameters.AddWithValue("now", now);
                await ins.ExecuteNonQueryAsync(cancellationToken);
            }
            catch (PostgresException ex) when (ex.SqlState == "23505")
            {
                throw new ConflictOperationException("VOID_ALREADY_REQUESTED", $"Invoice '{inv.InvoiceNo}' already has a pending or approved void request.");
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "CommercialPatronage",
                "RequestInvoiceVoid",
                "InvoiceVoidRequest",
                reqId.ToString(),
                $"Requested void for commercial invoice {inv.InvoiceNo}: {reason.Trim()}.",
                ReferenceNo: inv.OrSiRef ?? inv.InvoiceNo), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return new InvoiceVoidRequestDto(reqId, inv.Id, businessDate, reason.Trim(), "PENDING_APPROVAL", actor.UserId, null, null, now, null);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<InvoiceVoidRequestDto> ApproveInvoiceVoidAsync(Guid invoiceId, CancellationToken cancellationToken)
    {
        var approver = actorContext.RequireRole(CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
        await tenancyService.RequireLiveOrPilotAllowedAsync(allowPilot: false, cancellationToken);
        await tenancyService.RequireModuleEnabledAsync("CommercialPatronage", cancellationToken);

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            PatronageInvoiceDto inv;
            await using (var lockCmd = unitOfWork.Connection.CreateCommand())
            {
                lockCmd.Transaction = unitOfWork.CurrentTransaction;
                lockCmd.CommandText = """
                    SELECT id, invoice_no, member_id, buyer_name, item_id, item_name, business_date,
                           quantity, unit_price, total_amount, amount_paid, balance_due, payment_status,
                           or_si_ref, journal_entry_id, recorded_at_utc, description, remarks
                    FROM commercial.patronage_invoices
                    WHERE id = @id
                    FOR UPDATE;
                    """;
                lockCmd.Parameters.AddWithValue("id", invoiceId);
                await using var r = await lockCmd.ExecuteReaderAsync(cancellationToken);
                if (!await r.ReadAsync(cancellationToken))
                    throw new NotFoundDomainException($"Invoice '{invoiceId}' was not found.");
                inv = ReadInvoice(r);
            }

            InvoiceVoidRequestDto voidReq;
            await using (var selReq = unitOfWork.Connection.CreateCommand())
            {
                selReq.Transaction = unitOfWork.CurrentTransaction;
                selReq.CommandText = """
                    SELECT id, invoice_id, business_date, reason, status, prepared_by_user_id,
                           approved_by_user_id, reversal_journal_entry_id, created_at_utc, decided_at_utc
                    FROM commercial.invoice_void_requests
                    WHERE invoice_id = @iid AND status = 'PENDING_APPROVAL'
                    FOR UPDATE;
                    """;
                selReq.Parameters.AddWithValue("iid", invoiceId);
                await using var r = await selReq.ExecuteReaderAsync(cancellationToken);
                if (!await r.ReadAsync(cancellationToken))
                    throw new NotFoundDomainException($"No pending void request found for invoice '{inv.InvoiceNo}'.");
                voidReq = ReadVoidRequest(r);
            }

            var smallBranchOverride = await tenancyService.IsSmallBranchOverrideEnabledAsync(cancellationToken) &&
                                      approver.IsInRole(CooperativeRoles.BranchHead, CooperativeRoles.SystemAdmin);
            if (voidReq.PreparedByUserId == approver.UserId && !smallBranchOverride)
            {
                throw new ForbiddenOperationException("Maker-checker violation: voiding a commercial invoice requires a second distinct approver (Bookkeeper / Branch Head).");
            }

            if (!inv.JournalEntryId.HasValue)
            {
                throw new DomainRuleException("MISSING_JOURNAL_ENTRY", $"Invoice '{inv.InvoiceNo}' is not linked to a posted journal entry.");
            }

            // Re-validate void eligibility under row lock to prevent AR settlement / CBU debt offset TOCTOU & opening JV corruption
            var origTx = await EnsureInvoiceVoidEligibleInActiveTxAsync(inv, cancellationToken);

            var revJv = await accountingGl.ReverseJournalEntryInActiveTxAsync(
                inv.JournalEntryId.Value, voidReq.BusinessDate, voidReq.Reason, cancellationToken);

            // Offset Treasury receipt strictly by original cash receipt amount
            if (origTx is not null && origTx.Amount > 0m)
            {
                await treasuryService.RecordMovementInActiveTxAsync(new RecordTreasuryMovementCommand(
                    origTx.CashBankAccountId, voidReq.BusinessDate, "DISBURSEMENT", origTx.Amount,
                    $"[VOID] {inv.BuyerName}", "CommercialPatronage", $"VOID-SALE-{inv.Id}",
                    MemberId: inv.MemberId, OrCvRef: inv.OrSiRef ?? inv.InvoiceNo, JournalEntryId: revJv.Id), cancellationToken);
            }

            // Mark invoice VOIDED (balance_due = total_amount - amount_paid CHECK constraint stays satisfied by preserving amounts while setting payment_status = 'VOIDED', excluded from AR parity!)
            await using (var updInv = unitOfWork.Connection.CreateCommand())
            {
                updInv.Transaction = unitOfWork.CurrentTransaction;
                updInv.CommandText = "UPDATE commercial.patronage_invoices SET payment_status = 'VOIDED' WHERE id = @id;";
                updInv.Parameters.AddWithValue("id", inv.Id);
                await updInv.ExecuteNonQueryAsync(cancellationToken);
            }

            // Permanently burn physical BIR OR/SI serial as VOIDED
            await serialRegistry.VoidSerialBySourceInActiveTxAsync("CommercialPatronage", inv.Id.ToString(), voidReq.Reason, cancellationToken);

            var now = clock.UtcNow;
            await using (var updReq = unitOfWork.Connection.CreateCommand())
            {
                updReq.Transaction = unitOfWork.CurrentTransaction;
                updReq.CommandText = """
                    UPDATE commercial.invoice_void_requests
                    SET status = 'APPROVED', approved_by_user_id = @appr, reversal_journal_entry_id = @jeid, decided_at_utc = @now
                    WHERE id = @id;
                    """;
                updReq.Parameters.AddWithValue("appr", approver.UserId);
                updReq.Parameters.AddWithValue("jeid", revJv.Id);
                updReq.Parameters.AddWithValue("now", now);
                updReq.Parameters.AddWithValue("id", voidReq.Id);
                await updReq.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "CommercialPatronage",
                "ApproveInvoiceVoid",
                "InvoiceVoidRequest",
                voidReq.Id.ToString(),
                $"Voided invoice {inv.InvoiceNo} ({inv.TotalAmount:N2}; Paid {inv.AmountPaid:N2}; AR {inv.BalanceDue:N2}); GL reversal {revJv.VoucherNo}; BIR serial permanently VOIDED.",
                ReferenceNo: inv.OrSiRef ?? inv.InvoiceNo,
                OverrideUsed: voidReq.PreparedByUserId == approver.UserId && smallBranchOverride), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return voidReq with { Status = "APPROVED", ApprovedByUserId = approver.UserId, ReversalJournalEntryId = revJv.Id, DecidedAtUtc = now };
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<IReadOnlyList<InvoiceVoidRequestDto>> ListInvoiceVoidsAsync(string? status, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, invoice_id, business_date, reason, status, prepared_by_user_id,
                   approved_by_user_id, reversal_journal_entry_id, created_at_utc, decided_at_utc
            FROM commercial.invoice_void_requests
            WHERE (@st IS NULL OR status = @st)
            ORDER BY created_at_utc DESC
            LIMIT 200;
            """;
        var st = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();
        cmd.Parameters.Add(new NpgsqlParameter("st", NpgsqlDbType.Text) { Value = (object?)st ?? DBNull.Value });

        var list = new List<InvoiceVoidRequestDto>();
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await r.ReadAsync(cancellationToken))
        {
            list.Add(ReadVoidRequest(r));
        }

        return list;
    }

    public async Task<(PatronageInvoiceDto UpdatedInvoice, decimal OffsetApplied)> ApplyCapitalDebtOffsetToInvoiceInActiveTxAsync(
        Guid invoiceId,
        decimal offsetAmount,
        CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        var amt = Money.Php(offsetAmount).Amount;
        if (amt <= 0m)
        {
            throw new DomainRuleException("INVALID_OFFSET_AMOUNT", "Trade AR offset amount must be positive.");
        }

        PatronageInvoiceDto inv;
        await using (var lockCmd = unitOfWork.Connection.CreateCommand())
        {
            lockCmd.Transaction = unitOfWork.CurrentTransaction;
            lockCmd.CommandText = """
                SELECT id, invoice_no, member_id, buyer_name, item_id, item_name, business_date,
                       quantity, unit_price, total_amount, amount_paid, balance_due, payment_status,
                       or_si_ref, journal_entry_id, recorded_at_utc, description, remarks
                FROM commercial.patronage_invoices
                WHERE id = @id
                FOR UPDATE;
                """;
            lockCmd.Parameters.AddWithValue("id", invoiceId);
            await using var r = await lockCmd.ExecuteReaderAsync(cancellationToken);
            if (!await r.ReadAsync(cancellationToken))
                throw new NotFoundDomainException($"Invoice '{invoiceId}' was not found.");
            inv = ReadInvoice(r);
        }

        if (inv.PaymentStatus is "PAID" or "VOIDED" || inv.BalanceDue <= 0m)
        {
            throw new DomainRuleException("INVOICE_ALREADY_SETTLED", $"Invoice '{inv.InvoiceNo}' has no remaining AR balance.");
        }

        if (amt > inv.BalanceDue)
        {
            throw new DomainRuleException("OFFSET_EXCEEDS_AR", $"Offset amount {amt:N2} exceeds remaining invoice balance {inv.BalanceDue:N2}.");
        }

        var nextPaid = inv.AmountPaid + amt;
        var nextBalance = inv.TotalAmount - nextPaid;
        var nextStatus = nextBalance == 0m ? "PAID" : "PARTIALLY_PAID";

        await using (var updCmd = unitOfWork.Connection.CreateCommand())
        {
            updCmd.Transaction = unitOfWork.CurrentTransaction;
            updCmd.CommandText = "UPDATE commercial.patronage_invoices SET amount_paid = @paid, balance_due = @bal, payment_status = @st WHERE id = @id;";
            updCmd.Parameters.AddWithValue("paid", nextPaid);
            updCmd.Parameters.AddWithValue("bal", nextBalance);
            updCmd.Parameters.AddWithValue("st", nextStatus);
            updCmd.Parameters.AddWithValue("id", inv.Id);
            await updCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        return (inv with { AmountPaid = nextPaid, BalanceDue = nextBalance, PaymentStatus = nextStatus }, amt);
    }

    public async Task<PatronageInvoiceDto> PostOpeningTradeArInActiveTxAsync(
        Guid memberId,
        decimal openingTradeArBalance,
        DateOnly cutOffDate,
        Guid journalEntryId,
        CancellationToken cancellationToken)
    {
        var actor = actorContext.RequireAuthenticated();
        var amt = Money.Php(openingTradeArBalance).Amount;
        if (amt <= 0m)
            throw new DomainRuleException("INVALID_OPENING_TRADE_AR", "Opening Trade AR balance must be positive.");

        var member = await membershipService.GetMemberSummaryByIdAsync(memberId, cancellationToken);

        // Ensure an OPENING_TRADE_AR catalog item exists (auto-created cleanly so migration never requires pre-seeding catalog)
        Guid itemId;
        const string itemName = "Opening Trade AR Cut-Off Balance";
        await using (var findCmd = unitOfWork.Connection.CreateCommand())
        {
            findCmd.Transaction = unitOfWork.CurrentTransaction;
            findCmd.CommandText = "SELECT id FROM commercial.catalog_items WHERE item_code = 'OPENING_TRADE_AR' LIMIT 1;";
            var found = await findCmd.ExecuteScalarAsync(cancellationToken);
            if (found is Guid gid)
            {
                itemId = gid;
            }
            else
            {
                itemId = Guid.NewGuid();
                await using var insItem = unitOfWork.Connection.CreateCommand();
                insItem.Transaction = unitOfWork.CurrentTransaction;
                insItem.CommandText = """
                    INSERT INTO commercial.catalog_items
                        (id, item_code, item_name, item_category, unit_of_measure, default_unit_price, revenue_system_role, is_active, allow_price_override)
                    VALUES
                        (@id, 'OPENING_TRADE_AR', @name, 'SERVICE', 'balance', 0.00, @role, FALSE, TRUE);
                    """;
                insItem.Parameters.AddWithValue("id", itemId);
                insItem.Parameters.AddWithValue("name", itemName);
                insItem.Parameters.AddWithValue("role", SystemAccountRoles.ProductSales);
                await insItem.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        var invoiceId = Guid.NewGuid();
        var invoiceNo = await NextInvoiceNoAsync(cutOffDate, cancellationToken);
        var now = clock.UtcNow;

        await using (var insCmd = unitOfWork.Connection.CreateCommand())
        {
            insCmd.Transaction = unitOfWork.CurrentTransaction;
            insCmd.CommandText = """
                INSERT INTO commercial.patronage_invoices
                    (id, invoice_no, member_id, buyer_name, item_id, item_name, business_date, quantity, unit_price,
                     total_amount, amount_paid, balance_due, payment_status, or_si_ref, journal_entry_id,
                     recorded_by_user_id, recorded_at_utc, description, remarks)
                VALUES
                    (@id, @ino, @mid, @bname, @iid, @iname, @bdate, 1, @amt,
                     @amt, 0, @amt, 'UNPAID', 'OPENING', @jeid,
                     @uid, @now, 'Cut-off opening Trade Accounts Receivable', 'Migrated opening balance');
                """;
            insCmd.Parameters.AddWithValue("id", invoiceId);
            insCmd.Parameters.AddWithValue("ino", invoiceNo);
            insCmd.Parameters.AddWithValue("mid", memberId);
            insCmd.Parameters.AddWithValue("bname", member.FullName);
            insCmd.Parameters.AddWithValue("iid", itemId);
            insCmd.Parameters.AddWithValue("iname", itemName);
            insCmd.Parameters.AddWithValue("bdate", cutOffDate);
            insCmd.Parameters.AddWithValue("amt", amt);
            insCmd.Parameters.AddWithValue("jeid", journalEntryId);
            insCmd.Parameters.AddWithValue("uid", actor.UserId);
            insCmd.Parameters.AddWithValue("now", now);
            await insCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        return new PatronageInvoiceDto(
            invoiceId, invoiceNo, memberId, member.FullName, itemId, itemName, cutOffDate,
            1m, amt, amt, 0m, amt, "UNPAID", "OPENING", journalEntryId, now,
            "Cut-off opening Trade Accounts Receivable", "Migrated opening balance");
    }

    public async Task<MemberPatronageSummaryDto> GetMemberPatronageSummaryAsync(Guid memberId, CancellationToken cancellationToken, int? fiscalYear = null)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);

        var year = fiscalYear ?? clock.BusinessDate.Year;
        var fromDate = new DateOnly(year, 1, 1);
        var toDate = new DateOnly(year, 12, 31);

        decimal commercialTotal, openAr;
        await using (var cmd = unitOfWork.Connection.CreateCommand())
        {
            cmd.Transaction = unitOfWork.CurrentTransaction;
            cmd.CommandText = """
                SELECT COALESCE(SUM(total_amount) FILTER (WHERE business_date >= @from AND business_date <= @to AND COALESCE(or_si_ref, '') <> 'OPENING'), 0),
                       COALESCE(SUM(balance_due) FILTER (WHERE payment_status IN ('UNPAID', 'PARTIALLY_PAID')), 0)
                FROM commercial.patronage_invoices
                WHERE member_id = @mid AND payment_status <> 'VOIDED';
                """;
            cmd.Parameters.AddWithValue("mid", memberId);
            cmd.Parameters.AddWithValue("from", fromDate);
            cmd.Parameters.AddWithValue("to", toDate);
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
            await r.ReadAsync(cancellationToken);
            commercialTotal = r.GetDecimal(0);
            openAr = r.GetDecimal(1);
        }

        var toggles = await policyService.GetOperatingTogglesAsync(cancellationToken);
        var loanInterest = toggles.IncludeLoanInterestInPatronage
            ? await lendingService.GetMemberTotalLoanInterestPaidAsync(memberId, fromDate, toDate, cancellationToken)
            : 0m;

        return new MemberPatronageSummaryDto(
            memberId, commercialTotal, openAr, loanInterest,
            toggles.IncludeLoanInterestInPatronage, commercialTotal + loanInterest, year);
    }

    public async Task<IReadOnlyList<MemberAnnualPatronageRowDto>> ListAllMembersPatronageSummaryAsync(int fiscalYear, CancellationToken cancellationToken)
    {
        actorContext.RequireRole(
            CooperativeRoles.Bookkeeper, CooperativeRoles.BranchHead,
            CooperativeRoles.AuditOversight, CooperativeRoles.SystemAdmin);
        await unitOfWork.OpenAsync(cancellationToken);

        var fromDate = new DateOnly(fiscalYear, 1, 1);
        var toDate = new DateOnly(fiscalYear, 12, 31);
        var toggles = await policyService.GetOperatingTogglesAsync(cancellationToken);

        var commercialByMember = new Dictionary<Guid, (decimal Purchases, decimal OpenAr)>();
        await using (var cmd = unitOfWork.Connection.CreateCommand())
        {
            cmd.Transaction = unitOfWork.CurrentTransaction;
            cmd.CommandText = """
                SELECT member_id,
                       COALESCE(SUM(total_amount) FILTER (WHERE business_date >= @from AND business_date <= @to AND COALESCE(or_si_ref, '') <> 'OPENING'), 0),
                       COALESCE(SUM(balance_due) FILTER (WHERE payment_status IN ('UNPAID', 'PARTIALLY_PAID')), 0)
                FROM commercial.patronage_invoices
                WHERE member_id IS NOT NULL AND payment_status <> 'VOIDED'
                GROUP BY member_id;
                """;
            cmd.Parameters.AddWithValue("from", fromDate);
            cmd.Parameters.AddWithValue("to", toDate);
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                commercialByMember[r.GetGuid(0)] = (r.GetDecimal(1), r.GetDecimal(2));
            }
        }

        var members = await membershipService.ListMembersAsync(null, null, 2000, cancellationToken);
        var rows = new List<MemberAnnualPatronageRowDto>();
        foreach (var m in members)
        {
            var (purchases, openAr) = commercialByMember.TryGetValue(m.Id, out var c) ? c : (0m, 0m);
            var loanInt = toggles.IncludeLoanInterestInPatronage
                ? await lendingService.GetMemberTotalLoanInterestPaidAsync(m.Id, fromDate, toDate, cancellationToken)
                : 0m;
            if (purchases > 0m || openAr > 0m || loanInt > 0m)
            {
                rows.Add(new MemberAnnualPatronageRowDto(
                    m.Id, m.MemberCode, m.FullName, fiscalYear, purchases, openAr, loanInt, purchases + loanInt));
            }
        }

        return rows.OrderByDescending(r => r.TotalPatronageBase).ThenBy(r => r.MemberCode).ToList();
    }

    public async Task<decimal> GetMemberOpenTradeArAsync(Guid memberId, CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = "SELECT COALESCE(SUM(balance_due), 0) FROM commercial.patronage_invoices WHERE member_id = @mid AND payment_status IN ('UNPAID', 'PARTIALLY_PAID');";
        cmd.Parameters.AddWithValue("mid", memberId);
        return Convert.ToDecimal(await cmd.ExecuteScalarAsync(cancellationToken));
    }

    public async Task<IReadOnlyList<SubledgerParityCheckDto>> ComputeChecksAsync(
        Func<string, Task<decimal>> getGlBalanceByRoleAsync,
        CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = "SELECT COALESCE(SUM(balance_due), 0) FROM commercial.patronage_invoices WHERE payment_status IN ('UNPAID', 'PARTIALLY_PAID');";
        var subledger = Convert.ToDecimal(await cmd.ExecuteScalarAsync(cancellationToken));
        var glBal = await getGlBalanceByRoleAsync(SystemAccountRoles.TradeAccountsReceivable);

        return
        [
            new SubledgerParityCheckDto(
                "Commercial: Trade Accounts Receivable",
                SystemAccountRoles.TradeAccountsReceivable,
                subledger,
                glBal,
                subledger - glBal,
                subledger == glBal)
        ];
    }

    private async Task<CashTransactionDto?> EnsureInvoiceVoidEligibleInActiveTxAsync(PatronageInvoiceDto inv, CancellationToken cancellationToken)
    {
        if (inv.PaymentStatus == "VOIDED")
        {
            throw new ConflictOperationException("INVOICE_ALREADY_VOIDED", $"Invoice '{inv.InvoiceNo}' is already VOIDED.");
        }

        // Opening cut-off Trade AR rows share the cooperative-wide migration journal entry and cannot be voided individually
        if (string.Equals(inv.OrSiRef, "OPENING", StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainRuleException("OPENING_INVOICE_NOT_VOIDABLE", $"Opening cut-off Trade AR balance '{inv.InvoiceNo}' cannot be voided.");
        }

        await using (var itemChk = unitOfWork.Connection.CreateCommand())
        {
            itemChk.Transaction = unitOfWork.CurrentTransaction;
            itemChk.CommandText = "SELECT item_code FROM commercial.catalog_items WHERE id = @iid;";
            itemChk.Parameters.AddWithValue("iid", inv.ItemId);
            var itemCode = (await itemChk.ExecuteScalarAsync(cancellationToken))?.ToString();
            if (string.Equals(itemCode, "OPENING_TRADE_AR", StringComparison.OrdinalIgnoreCase))
            {
                throw new DomainRuleException("OPENING_INVOICE_NOT_VOIDABLE", $"Opening cut-off Trade AR balance '{inv.InvoiceNo}' cannot be voided.");
            }
        }

        await using (var setChk = unitOfWork.Connection.CreateCommand())
        {
            setChk.Transaction = unitOfWork.CurrentTransaction;
            setChk.CommandText = "SELECT COUNT(*) FROM commercial.patronage_ar_settlements WHERE invoice_id = @iid;";
            setChk.Parameters.AddWithValue("iid", inv.Id);
            if (Convert.ToInt64(await setChk.ExecuteScalarAsync(cancellationToken)) > 0)
            {
                throw new DomainRuleException("INVOICE_HAS_AR_SETTLEMENTS", $"Invoice '{inv.InvoiceNo}' already has subsequent AR settlement rows and cannot be voided directly.");
            }
        }

        var origTx = await treasuryService.FindTransactionBySourceEventIdAsync($"SALE-{inv.Id}", cancellationToken);
        var originalCashPaid = origTx?.Amount ?? 0m;
        if (inv.AmountPaid != originalCashPaid)
        {
            throw new DomainRuleException(
                "INVOICE_MODIFIED_BY_OFFSET",
                $"Invoice '{inv.InvoiceNo}' paid amount ({inv.AmountPaid:N2}) differs from original cash receipt ({originalCashPaid:N2}), e.g. due to a CBU debt offset, and cannot be voided directly.");
        }

        return origTx;
    }

    private async Task<string> NextInvoiceNoAsync(DateOnly date, CancellationToken cancellationToken)
    {
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = "SELECT nextval('commercial.invoice_no_seq');";
        var seq = Convert.ToInt64(await cmd.ExecuteScalarAsync(cancellationToken));
        return $"PAT-{date:yyyy}-{seq:D5}";
    }

    private async Task<string> NextArSettlementNoAsync(DateOnly date, CancellationToken cancellationToken)
    {
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = "SELECT nextval('commercial.ar_settle_seq');";
        var seq = Convert.ToInt64(await cmd.ExecuteScalarAsync(cancellationToken));
        return $"ARS-{date:yyyy}-{seq:D5}";
    }

    private static InvoiceVoidRequestDto ReadVoidRequest(NpgsqlDataReader r) =>
        new(
            r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<DateOnly>(2), r.GetString(3),
            r.GetString(4), r.GetGuid(5),
            r.IsDBNull(6) ? null : r.GetGuid(6),
            r.IsDBNull(7) ? null : r.GetGuid(7),
            r.GetFieldValue<DateTimeOffset>(8),
            r.IsDBNull(9) ? null : r.GetFieldValue<DateTimeOffset>(9));

    private static PatronageInvoiceDto ReadInvoice(NpgsqlDataReader r) =>
        new(
            r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3),
            r.GetGuid(4), r.GetString(5), r.GetFieldValue<DateOnly>(6), r.GetDecimal(7),
            r.GetDecimal(8), r.GetDecimal(9), r.GetDecimal(10), r.GetDecimal(11),
            r.GetString(12), r.IsDBNull(13) ? null : r.GetString(13),
            r.IsDBNull(14) ? null : r.GetGuid(14), r.GetFieldValue<DateTimeOffset>(15),
            r.FieldCount > 16 && !r.IsDBNull(16) ? r.GetString(16) : null,
            r.FieldCount > 17 && !r.IsDBNull(17) ? r.GetString(17) : null);
}
