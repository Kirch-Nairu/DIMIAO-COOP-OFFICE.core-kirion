using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.AuditPrivacy.Contracts;
using DiCoPro.Modules.Membership.Contracts;
using DiCoPro.Modules.Membership.Domain;
using DiCoPro.Modules.PlatformTenancy.Contracts;
using DiCoPro.Modules.PolicyRules.Contracts;
using Npgsql;

namespace DiCoPro.Modules.Membership.Infrastructure;

public sealed class MembershipService(
    IUnitOfWork unitOfWork,
    IBusinessClock clock,
    IActorContext actorContext,
    IPlatformTenancyService tenancyService,
    IPolicyRulesService policyService,
    IAuditPrivacyService auditService) : IMembershipService
{
    public async Task<MemberSummaryDto> RegisterMemberAsync(RegisterMemberCommand command, CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.LoanOfficer, CooperativeRoles.Bookkeeper, CooperativeRoles.Cashier, CooperativeRoles.SystemAdmin);
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var created = await RegisterMemberInActiveTxAsync(command, cancellationToken);
            await unitOfWork.CommitAsync(cancellationToken);
            return created;
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<MemberSummaryDto> RegisterMemberInActiveTxAsync(RegisterMemberCommand command, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        if (string.IsNullOrWhiteSpace(command.FirstName) || string.IsNullOrWhiteSpace(command.LastName))
        {
            throw new DomainRuleException("MEMBER_NAME_REQUIRED", "Member first name and last name are required.");
        }

        var memberType = string.IsNullOrWhiteSpace(command.MembershipType)
            ? MembershipTypes.Regular
            : command.MembershipType.Trim().ToUpperInvariant();
        if (memberType is not (MembershipTypes.Regular or MembershipTypes.Associate))
        {
            throw new DomainRuleException("INVALID_MEMBERSHIP_TYPE", $"Unsupported membership type '{memberType}'.");
        }

        var status = string.IsNullOrWhiteSpace(command.MembershipStatus)
            ? MembershipStatuses.Active
            : command.MembershipStatus.Trim().ToUpperInvariant();

        string memberCode;
        if (string.IsNullOrWhiteSpace(command.MemberCode))
        {
            var office = await tenancyService.GetOfficeProfileAsync(cancellationToken);
            var prefixUpper = office.MemberIdPrefix.Trim().ToUpperInvariant();

            // Advance the sequence past any CSV-imported or explicitly-numbered codes matching this prefix
            await using (var maxCmd = unitOfWork.Connection.CreateCommand())
            {
                maxCmd.Transaction = unitOfWork.CurrentTransaction;
                maxCmd.CommandText = """
                    SELECT COALESCE(MAX(CAST(substring(member_code FROM length(@prefix) + 1) AS BIGINT)), 0)
                    FROM membership.members
                    WHERE upper(member_code) LIKE @like
                      AND substring(member_code FROM length(@prefix) + 1) ~ '^[0-9]+$';
                    """;
                maxCmd.Parameters.AddWithValue("prefix", prefixUpper);
                maxCmd.Parameters.AddWithValue("like", prefixUpper + "%");
                var maxExisting = Convert.ToInt64(await maxCmd.ExecuteScalarAsync(cancellationToken));

                if (maxExisting > 0)
                {
                    await using var syncCmd = unitOfWork.Connection.CreateCommand();
                    syncCmd.Transaction = unitOfWork.CurrentTransaction;
                    syncCmd.CommandText = """
                        SELECT setval(
                            'membership.member_code_seq',
                            GREATEST(@maxExisting, CASE WHEN is_called THEN last_value ELSE 0 END),
                            true
                        )
                        FROM membership.member_code_seq;
                        """;
                    syncCmd.Parameters.AddWithValue("maxExisting", maxExisting);
                    await syncCmd.ExecuteScalarAsync(cancellationToken);
                }
            }

            await using var seqCmd = unitOfWork.Connection.CreateCommand();
            seqCmd.Transaction = unitOfWork.CurrentTransaction;
            seqCmd.CommandText = "SELECT nextval('membership.member_code_seq');";
            var seq = Convert.ToInt64(await seqCmd.ExecuteScalarAsync(cancellationToken));
            memberCode = $"{office.MemberIdPrefix}{seq.ToString().PadLeft(office.MemberIdPadLength, '0')}";
        }
        else
        {
            memberCode = command.MemberCode.Trim().ToUpperInvariant();
        }

        var id = Guid.NewGuid();
        var now = clock.UtcNow;

        try
        {
            await using var cmd = unitOfWork.Connection.CreateCommand();
            cmd.Transaction = unitOfWork.CurrentTransaction;
            cmd.CommandText = """
                INSERT INTO membership.members
                    (id, member_code, first_name, middle_name, last_name, suffix,
                     membership_type, membership_status, date_joined, birthdate, sex, civil_status,
                     address, municipality, province, contact_number, email,
                     ncfrs_registered, ncfrs_number, is_coconut_farmer, is_rice_farmer,
                     farm_area_hectares, farm_location, emergency_contact, emergency_contact_no,
                     occupation, spouse_next_of_kin, remarks, created_at_utc, updated_at_utc)
                VALUES
                    (@id, @code, @fn, @mn, @ln, @suf,
                     @mtype, @mstat, @djoin, @bdate, @sex, @civil,
                     @addr, @mun, @prov, @phone, @email,
                     @ncfrs, @ncfrsno, @coco, @rice,
                     @farea, @floc, @econtact, @ephone,
                     @occ, @spouse, @rem, @now, @now);
                """;
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("code", memberCode);
            cmd.Parameters.AddWithValue("fn", command.FirstName.Trim());
            cmd.Parameters.AddWithValue("mn", (object?)command.MiddleName?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("ln", command.LastName.Trim());
            cmd.Parameters.AddWithValue("suf", (object?)command.Suffix?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("mtype", memberType);
            cmd.Parameters.AddWithValue("mstat", status);
            cmd.Parameters.AddWithValue("djoin", command.DateJoined);
            cmd.Parameters.AddWithValue("bdate", (object?)command.Birthdate ?? DBNull.Value);
            cmd.Parameters.AddWithValue("sex", (object?)command.Sex?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("civil", (object?)command.CivilStatus?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("addr", (object?)command.Address?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("mun", (object?)command.Municipality?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("prov", (object?)command.Province?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("phone", (object?)command.ContactNumber?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("email", (object?)command.Email?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("ncfrs", command.NcfrsRegistered);
            cmd.Parameters.AddWithValue("ncfrsno", (object?)command.NcfrsNumber?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("coco", command.IsCoconutFarmer);
            cmd.Parameters.AddWithValue("rice", command.IsRiceFarmer);
            cmd.Parameters.AddWithValue("farea", (object?)command.FarmAreaHectares ?? DBNull.Value);
            cmd.Parameters.AddWithValue("floc", (object?)command.FarmLocation?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("econtact", (object?)command.EmergencyContact?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("ephone", (object?)command.EmergencyContactNo?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("occ", (object?)command.Occupation?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("spouse", (object?)command.SpouseNextOfKin?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("rem", (object?)command.Remarks?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("now", now);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (PostgresException ex) when (ex.SqlState == "23505")
        {
            throw new ConflictOperationException("DUPLICATE_MEMBER_CODE", $"Member code '{memberCode}' already exists.");
        }

        var fullName = MemberPrivacyAndMigsDomain.ComposeFullName(command.FirstName, command.MiddleName, command.LastName, command.Suffix);
        await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
            "Membership",
            "RegisterMember",
            "Member",
            id.ToString(),
            $"Registered member {memberCode} ({fullName}, {memberType}, {status}).",
            ReferenceNo: memberCode), cancellationToken);

        return new MemberSummaryDto(
            id, memberCode, fullName, memberType, status, command.DateJoined,
            command.Municipality?.Trim(), command.Province?.Trim(),
            MemberPrivacyAndMigsDomain.MaskPhone(command.ContactNumber),
            command.NcfrsRegistered,
            MemberPrivacyAndMigsDomain.MaskIdentifier(command.NcfrsNumber),
            command.IsCoconutFarmer, command.IsRiceFarmer, command.FarmAreaHectares);
    }

    public async Task<MemberProfileDto> UpdateMemberAsync(Guid memberId, UpdateMemberCommand command, CancellationToken cancellationToken)
    {
        actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.LoanOfficer, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        if (string.IsNullOrWhiteSpace(command.FirstName) || string.IsNullOrWhiteSpace(command.LastName))
        {
            throw new DomainRuleException("MEMBER_NAME_REQUIRED", "Member first name and last name are required.");
        }

        var memberType = string.IsNullOrWhiteSpace(command.MembershipType)
            ? MembershipTypes.Regular
            : command.MembershipType.Trim().ToUpperInvariant();
        if (memberType is not (MembershipTypes.Regular or MembershipTypes.Associate))
        {
            throw new DomainRuleException("INVALID_MEMBERSHIP_TYPE", $"Unsupported membership type '{memberType}'.");
        }

        var status = string.IsNullOrWhiteSpace(command.MembershipStatus)
            ? MembershipStatuses.Active
            : command.MembershipStatus.Trim().ToUpperInvariant();
        if (status is not (MembershipStatuses.Active or MembershipStatuses.Inactive or MembershipStatuses.Suspended or MembershipStatuses.Withdrawn or MembershipStatuses.Deceased))
        {
            throw new DomainRuleException("INVALID_MEMBERSHIP_STATUS", $"Unsupported membership status '{status}'.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            string memberCode, prevType, prevStatus;
            DateOnly? curBirthdate;
            string? curAddr, curPhone, curEmail, curNcfrsNo, curFarmLoc, curEContact, curEPhone, curSpouse;
            await using (var lockCmd = unitOfWork.Connection.CreateCommand())
            {
                lockCmd.Transaction = unitOfWork.CurrentTransaction;
                lockCmd.CommandText = """
                    SELECT member_code, membership_type, membership_status, birthdate, address, contact_number, email,
                           ncfrs_number, farm_location, emergency_contact, emergency_contact_no, spouse_next_of_kin
                    FROM membership.members
                    WHERE id = @id
                    FOR UPDATE;
                    """;
                lockCmd.Parameters.AddWithValue("id", memberId);
                await using var r = await lockCmd.ExecuteReaderAsync(cancellationToken);
                if (!await r.ReadAsync(cancellationToken))
                {
                    throw new NotFoundDomainException($"Member '{memberId}' was not found.");
                }

                memberCode = r.GetString(0);
                prevType = r.GetString(1);
                prevStatus = r.GetString(2);
                curBirthdate = r.IsDBNull(3) ? null : r.GetFieldValue<DateOnly>(3);
                curAddr = r.IsDBNull(4) ? null : r.GetString(4);
                curPhone = r.IsDBNull(5) ? null : r.GetString(5);
                curEmail = r.IsDBNull(6) ? null : r.GetString(6);
                curNcfrsNo = r.IsDBNull(7) ? null : r.GetString(7);
                curFarmLoc = r.IsDBNull(8) ? null : r.GetString(8);
                curEContact = r.IsDBNull(9) ? null : r.GetString(9);
                curEPhone = r.IsDBNull(10) ? null : r.GetString(10);
                curSpouse = r.IsDBNull(11) ? null : r.GetString(11);
            }

            var keep = command.PreserveMaskedPii;
            var nextBirthdate = keep && command.Birthdate is null ? curBirthdate : command.Birthdate;
            var nextAddr = keep && string.IsNullOrWhiteSpace(command.Address) ? curAddr : command.Address?.Trim();
            var nextPhone = keep && string.IsNullOrWhiteSpace(command.ContactNumber) ? curPhone : command.ContactNumber?.Trim();
            var nextEmail = keep && string.IsNullOrWhiteSpace(command.Email) ? curEmail : command.Email?.Trim();
            var nextNcfrsNo = !command.NcfrsRegistered
                ? null
                : (keep && string.IsNullOrWhiteSpace(command.NcfrsNumber) ? curNcfrsNo : command.NcfrsNumber?.Trim());
            var nextFarmLoc = keep && string.IsNullOrWhiteSpace(command.FarmLocation) ? curFarmLoc : command.FarmLocation?.Trim();
            var nextEContact = keep && string.IsNullOrWhiteSpace(command.EmergencyContact) ? curEContact : command.EmergencyContact?.Trim();
            var nextEPhone = keep && string.IsNullOrWhiteSpace(command.EmergencyContactNo) ? curEPhone : command.EmergencyContactNo?.Trim();
            var nextSpouse = keep && string.IsNullOrWhiteSpace(command.SpouseNextOfKin) ? curSpouse : command.SpouseNextOfKin?.Trim();

            var now = clock.UtcNow;
            await using (var updCmd = unitOfWork.Connection.CreateCommand())
            {
                updCmd.Transaction = unitOfWork.CurrentTransaction;
                updCmd.CommandText = """
                    UPDATE membership.members
                    SET first_name = @fn,
                        middle_name = @mn,
                        last_name = @ln,
                        suffix = @suf,
                        membership_type = @mtype,
                        membership_status = @mstat,
                        date_joined = @djoin,
                        birthdate = @bdate,
                        sex = @sex,
                        civil_status = @civil,
                        address = @addr,
                        municipality = @mun,
                        province = @prov,
                        contact_number = @phone,
                        email = @email,
                        ncfrs_registered = @ncfrs,
                        ncfrs_number = @ncfrsno,
                        is_coconut_farmer = @coco,
                        is_rice_farmer = @rice,
                        farm_area_hectares = @farea,
                        farm_location = @floc,
                        emergency_contact = @econtact,
                        emergency_contact_no = @ephone,
                        occupation = @occ,
                        spouse_next_of_kin = @spouse,
                        remarks = @rem,
                        updated_at_utc = @now
                    WHERE id = @id;
                    """;
                updCmd.Parameters.AddWithValue("id", memberId);
                updCmd.Parameters.AddWithValue("fn", command.FirstName.Trim());
                updCmd.Parameters.AddWithValue("mn", (object?)command.MiddleName?.Trim() ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("ln", command.LastName.Trim());
                updCmd.Parameters.AddWithValue("suf", (object?)command.Suffix?.Trim() ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("mtype", memberType);
                updCmd.Parameters.AddWithValue("mstat", status);
                updCmd.Parameters.AddWithValue("djoin", command.DateJoined);
                updCmd.Parameters.AddWithValue("bdate", (object?)nextBirthdate ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("sex", (object?)command.Sex?.Trim() ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("civil", (object?)command.CivilStatus?.Trim() ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("addr", (object?)nextAddr ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("mun", (object?)command.Municipality?.Trim() ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("prov", (object?)command.Province?.Trim() ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("phone", (object?)nextPhone ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("email", (object?)nextEmail ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("ncfrs", command.NcfrsRegistered);
                updCmd.Parameters.AddWithValue("ncfrsno", (object?)nextNcfrsNo ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("coco", command.IsCoconutFarmer);
                updCmd.Parameters.AddWithValue("rice", command.IsRiceFarmer);
                updCmd.Parameters.AddWithValue("farea", (object?)command.FarmAreaHectares ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("floc", (object?)nextFarmLoc ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("econtact", (object?)nextEContact ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("ephone", (object?)nextEPhone ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("occ", (object?)command.Occupation?.Trim() ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("spouse", (object?)nextSpouse ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("rem", (object?)command.Remarks?.Trim() ?? DBNull.Value);
                updCmd.Parameters.AddWithValue("now", now);
                await updCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Membership",
                "UpdateMember",
                "Member",
                memberId.ToString(),
                $"Updated member {memberCode}: Type {prevType} -> {memberType}, Status {prevStatus} -> {status}.",
                ReferenceNo: memberCode,
                BeforeState: new { MembershipType = prevType, MembershipStatus = prevStatus },
                AfterState: new { MembershipType = memberType, MembershipStatus = status }), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return await GetMemberProfileAsync(memberId, includeUnmaskedPii: false, piiAccessReason: null, cancellationToken);
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<IReadOnlyList<MemberSummaryDto>> ListMembersAsync(string? search, string? status, int limit, CancellationToken cancellationToken)
    {
        var (items, _) = await ListMembersPagedAsync(search, status, page: 1, pageSize: Math.Clamp(limit, 1, 2000), cancellationToken);
        return items;
    }

    public async Task<(IReadOnlyList<MemberSummaryDto> Items, int TotalCount)> ListMembersPagedAsync(
        string? search,
        string? status,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);

        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 2000);
        var offset = (safePage - 1) * safeSize;
        var s = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        var st = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();
        var likeVal = s is null ? null : $"%{s}%";

        int totalCount;
        await using (var countCmd = unitOfWork.Connection.CreateCommand())
        {
            countCmd.Transaction = unitOfWork.CurrentTransaction;
            countCmd.CommandText = """
                SELECT COUNT(*)
                FROM membership.members
                WHERE (@status IS NULL OR membership_status = @status)
                  AND (@search IS NULL OR member_code ILIKE @like OR first_name ILIKE @like OR last_name ILIKE @like
                       OR (first_name || ' ' || last_name) ILIKE @like OR COALESCE(municipality, '') ILIKE @like);
                """;
            countCmd.Parameters.Add(new NpgsqlParameter("status", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)st ?? DBNull.Value });
            countCmd.Parameters.Add(new NpgsqlParameter("search", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)s ?? DBNull.Value });
            countCmd.Parameters.Add(new NpgsqlParameter("like", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)likeVal ?? DBNull.Value });
            totalCount = Convert.ToInt32(await countCmd.ExecuteScalarAsync(cancellationToken));
        }

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, member_code, first_name, middle_name, last_name, suffix,
                   membership_type, membership_status, date_joined, municipality, province,
                   contact_number, ncfrs_registered, ncfrs_number,
                   is_coconut_farmer, is_rice_farmer, farm_area_hectares
            FROM membership.members
            WHERE (@status IS NULL OR membership_status = @status)
              AND (@search IS NULL OR member_code ILIKE @like OR first_name ILIKE @like OR last_name ILIKE @like
                   OR (first_name || ' ' || last_name) ILIKE @like OR COALESCE(municipality, '') ILIKE @like)
            ORDER BY member_code ASC
            LIMIT @lim OFFSET @off;
            """;
        cmd.Parameters.Add(new NpgsqlParameter("status", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)st ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("search", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)s ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("like", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)likeVal ?? DBNull.Value });
        cmd.Parameters.AddWithValue("lim", safeSize);
        cmd.Parameters.AddWithValue("off", offset);

        var list = new List<MemberSummaryDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(ReadSummary(reader));
        }

        return (list, totalCount);
    }

    public async Task<MemberProfileDto> GetMemberProfileAsync(
        Guid memberId,
        bool includeUnmaskedPii,
        string? piiAccessReason,
        CancellationToken cancellationToken,
        string? confirmingPassword = null)
    {
        actorContext.RequireAuthenticated();
        if (includeUnmaskedPii)
        {
            if (string.IsNullOrWhiteSpace(piiAccessReason) || piiAccessReason.Trim().Length < 4)
            {
                throw new DomainRuleException(
                    "PII_ACCESS_REASON_REQUIRED",
                    "RA 10173 control: an explicit business reason (min 4 characters) is required to view unmasked member PII.");
            }

            await tenancyService.VerifyCurrentUserPasswordAsync(confirmingPassword ?? string.Empty, cancellationToken);
        }

        await unitOfWork.OpenAsync(cancellationToken);
        MemberProfileDto profile;

        await using (var cmd = unitOfWork.Connection.CreateCommand())
        {
            cmd.Transaction = unitOfWork.CurrentTransaction;
            cmd.CommandText = """
                SELECT id, member_code, first_name, middle_name, last_name, suffix,
                       membership_type, membership_status, date_joined, birthdate, sex, civil_status,
                       address, municipality, province, contact_number, email,
                       ncfrs_registered, ncfrs_number, is_coconut_farmer, is_rice_farmer,
                       farm_area_hectares, farm_location, emergency_contact, emergency_contact_no,
                       occupation, spouse_next_of_kin, remarks
                FROM membership.members
                WHERE id = @id;
                """;
            cmd.Parameters.AddWithValue("id", memberId);

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                throw new NotFoundDomainException($"Member '{memberId}' was not found.");
            }

            var fn = reader.GetString(2);
            var mn = reader.IsDBNull(3) ? null : reader.GetString(3);
            var ln = reader.GetString(4);
            var suf = reader.IsDBNull(5) ? null : reader.GetString(5);
            var addr = reader.IsDBNull(12) ? null : reader.GetString(12);
            var mun = reader.IsDBNull(13) ? null : reader.GetString(13);
            var prov = reader.IsDBNull(14) ? null : reader.GetString(14);
            var phone = reader.IsDBNull(15) ? null : reader.GetString(15);
            var email = reader.IsDBNull(16) ? null : reader.GetString(16);
            var ncfrsNo = reader.IsDBNull(18) ? null : reader.GetString(18);
            var farmLoc = reader.IsDBNull(22) ? null : reader.GetString(22);
            var eContact = reader.IsDBNull(23) ? null : reader.GetString(23);
            var ePhone = reader.IsDBNull(24) ? null : reader.GetString(24);
            var spouse = reader.IsDBNull(26) ? null : reader.GetString(26);
            var remarks = reader.IsDBNull(27) ? null : reader.GetString(27);

            profile = new MemberProfileDto(
                reader.GetGuid(0),
                reader.GetString(1),
                fn, mn, ln, suf,
                MemberPrivacyAndMigsDomain.ComposeFullName(fn, mn, ln, suf),
                reader.GetString(6),
                reader.GetString(7),
                reader.GetFieldValue<DateOnly>(8),
                includeUnmaskedPii ? (reader.IsDBNull(9) ? null : reader.GetFieldValue<DateOnly>(9)) : null,
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetString(11),
                includeUnmaskedPii ? addr : MemberPrivacyAndMigsDomain.MaskAddress(addr, mun, prov),
                mun,
                prov,
                includeUnmaskedPii ? phone : MemberPrivacyAndMigsDomain.MaskPhone(phone),
                includeUnmaskedPii ? email : MemberPrivacyAndMigsDomain.MaskEmail(email),
                reader.GetBoolean(17),
                includeUnmaskedPii ? ncfrsNo : MemberPrivacyAndMigsDomain.MaskIdentifier(ncfrsNo),
                reader.GetBoolean(19),
                reader.GetBoolean(20),
                reader.IsDBNull(21) ? null : reader.GetDecimal(21),
                includeUnmaskedPii ? farmLoc : MemberPrivacyAndMigsDomain.MaskFarmLocation(farmLoc),
                includeUnmaskedPii ? eContact : MemberPrivacyAndMigsDomain.MaskPersonName(eContact),
                includeUnmaskedPii ? ePhone : MemberPrivacyAndMigsDomain.MaskPhone(ePhone),
                reader.IsDBNull(25) ? null : reader.GetString(25),
                includeUnmaskedPii ? spouse : MemberPrivacyAndMigsDomain.MaskPersonName(spouse),
                includeUnmaskedPii,
                remarks);
        }

        if (includeUnmaskedPii)
        {
            await auditService.WritePiiAccessAsync(new WritePiiAccessCommand(
                "MEMBER_PROFILE_UNMASKED",
                memberId,
                piiAccessReason!.Trim()), cancellationToken);
        }

        return profile;
    }

    public async Task<MemberSummaryDto> GetMemberSummaryByIdAsync(Guid memberId, CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, member_code, first_name, middle_name, last_name, suffix,
                   membership_type, membership_status, date_joined, municipality, province,
                   contact_number, ncfrs_registered, ncfrs_number,
                   is_coconut_farmer, is_rice_farmer, farm_area_hectares
            FROM membership.members
            WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("id", memberId);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new NotFoundDomainException($"Member '{memberId}' was not found.");
        }

        return ReadSummary(reader);
    }

    public async Task<MemberSummaryDto?> FindMemberSummaryByCodeAsync(string memberCode, CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, member_code, first_name, middle_name, last_name, suffix,
                   membership_type, membership_status, date_joined, municipality, province,
                   contact_number, ncfrs_registered, ncfrs_number,
                   is_coconut_farmer, is_rice_farmer, farm_area_hectares
            FROM membership.members
            WHERE member_code = @code;
            """;
        cmd.Parameters.AddWithValue("code", memberCode.Trim().ToUpperInvariant());

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadSummary(reader) : null;
    }

    public async Task<SeminarRecordDto> RecordSeminarAsync(
        Guid memberId,
        string title,
        string category,
        DateOnly seminarDate,
        decimal hours,
        string? venue,
        CancellationToken cancellationToken,
        DateOnly? dateTo = null,
        string? organizer = null,
        bool certificateIssued = false,
        string? certificateRef = null,
        string? remarks = null)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.LoanOfficer, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new DomainRuleException("SEMINAR_TITLE_REQUIRED", "Seminar title is required.");
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var member = await GetMemberSummaryByIdAsync(memberId, cancellationToken);
            var id = Guid.NewGuid();
            var now = clock.UtcNow;
            var cat = string.IsNullOrWhiteSpace(category) ? "OTHER" : category.Trim().ToUpperInvariant();

            await using var cmd = unitOfWork.Connection.CreateCommand();
            cmd.Transaction = unitOfWork.CurrentTransaction;
            cmd.CommandText = """
                INSERT INTO membership.seminars_trainings
                    (id, member_id, seminar_title, seminar_category, seminar_date, date_to, hours, venue,
                     organizer, certificate_issued, certificate_ref, remarks, recorded_by_user_id, recorded_at_utc)
                VALUES
                    (@id, @mid, @title, @cat, @sdate, @dto, @hrs, @venue,
                     @org, @cert, @certref, @rem, @uid, @now);
                """;
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("mid", memberId);
            cmd.Parameters.AddWithValue("title", title.Trim());
            cmd.Parameters.AddWithValue("cat", cat);
            cmd.Parameters.AddWithValue("sdate", seminarDate);
            cmd.Parameters.AddWithValue("dto", (object?)dateTo ?? DBNull.Value);
            cmd.Parameters.AddWithValue("hrs", Math.Max(0m, hours));
            cmd.Parameters.AddWithValue("venue", (object?)venue?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("org", (object?)organizer?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("cert", certificateIssued);
            cmd.Parameters.AddWithValue("certref", (object?)certificateRef?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("rem", (object?)remarks?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("uid", actor.UserId);
            cmd.Parameters.AddWithValue("now", now);
            await cmd.ExecuteNonQueryAsync(cancellationToken);

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Membership",
                "RecordSeminar",
                "SeminarRecord",
                id.ToString(),
                $"Recorded seminar '{title.Trim()}' ({cat}, {seminarDate:yyyy-MM-dd}) for member {member.MemberCode}.",
                ReferenceNo: member.MemberCode), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return new SeminarRecordDto(
                id, memberId, title.Trim(), cat, seminarDate, Math.Max(0m, hours), venue?.Trim(), now,
                dateTo, organizer?.Trim(), certificateIssued, certificateRef?.Trim(), remarks?.Trim());
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<IReadOnlyList<SeminarRecordDto>> ListMemberSeminarsAsync(Guid memberId, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, member_id, seminar_title, seminar_category, seminar_date, hours, venue, recorded_at_utc,
                   date_to, organizer, certificate_issued, certificate_ref, remarks
            FROM membership.seminars_trainings
            WHERE member_id = @mid
            ORDER BY seminar_date DESC;
            """;
        cmd.Parameters.AddWithValue("mid", memberId);

        var list = new List<SeminarRecordDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new SeminarRecordDto(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3),
                reader.GetFieldValue<DateOnly>(4), reader.GetDecimal(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.GetFieldValue<DateTimeOffset>(7),
                reader.IsDBNull(8) ? null : reader.GetFieldValue<DateOnly>(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.GetBoolean(10),
                reader.IsDBNull(11) ? null : reader.GetString(11),
                reader.IsDBNull(12) ? null : reader.GetString(12)));
        }

        return list;
    }

    public async Task<MemberActivityDto> RecordActivityAsync(
        Guid memberId,
        DateOnly activityDate,
        string activityType,
        string description,
        CancellationToken cancellationToken,
        string? roleParticipation = null,
        decimal? hoursQuantity = null,
        string? organizerUnit = null,
        string? evidenceRef = null,
        string? remarks = null)
    {
        var actor = actorContext.RequireRole(CooperativeRoles.BranchHead, CooperativeRoles.LoanOfficer, CooperativeRoles.Bookkeeper, CooperativeRoles.SystemAdmin);
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var member = await GetMemberSummaryByIdAsync(memberId, cancellationToken);
            var id = Guid.NewGuid();
            var now = clock.UtcNow;

            await using var cmd = unitOfWork.Connection.CreateCommand();
            cmd.Transaction = unitOfWork.CurrentTransaction;
            cmd.CommandText = """
                INSERT INTO membership.member_activities
                    (id, member_id, activity_date, activity_type, description, role_participation,
                     hours_quantity, organizer_unit, evidence_ref, remarks, recorded_by_user_id, recorded_at_utc)
                VALUES
                    (@id, @mid, @adate, @atype, @desc, @rpart,
                     @hqty, @orgu, @evref, @rem, @uid, @now);
                """;
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("mid", memberId);
            cmd.Parameters.AddWithValue("adate", activityDate);
            cmd.Parameters.AddWithValue("atype", activityType.Trim().ToUpperInvariant());
            cmd.Parameters.AddWithValue("desc", description.Trim());
            cmd.Parameters.AddWithValue("rpart", (object?)roleParticipation?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("hqty", (object?)hoursQuantity ?? DBNull.Value);
            cmd.Parameters.AddWithValue("orgu", (object?)organizerUnit?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("evref", (object?)evidenceRef?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("rem", (object?)remarks?.Trim() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("uid", actor.UserId);
            cmd.Parameters.AddWithValue("now", now);
            await cmd.ExecuteNonQueryAsync(cancellationToken);

            await auditService.WriteAuditEventAsync(new WriteAuditEventCommand(
                "Membership",
                "RecordMemberActivity",
                "MemberActivity",
                id.ToString(),
                $"Recorded activity '{activityType}' for {member.MemberCode}: {description.Trim()}",
                ReferenceNo: member.MemberCode), cancellationToken);

            await unitOfWork.CommitAsync(cancellationToken);
            return new MemberActivityDto(
                id, memberId, activityDate, activityType.Trim().ToUpperInvariant(), description.Trim(), now,
                roleParticipation?.Trim(), hoursQuantity, organizerUnit?.Trim(), evidenceRef?.Trim(), remarks?.Trim());
        }
        catch
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<IReadOnlyList<MemberActivityDto>> ListMemberActivitiesAsync(Guid memberId, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, member_id, activity_date, activity_type, description, recorded_at_utc,
                   role_participation, hours_quantity, organizer_unit, evidence_ref, remarks
            FROM membership.member_activities
            WHERE member_id = @mid
            ORDER BY activity_date DESC;
            """;
        cmd.Parameters.AddWithValue("mid", memberId);

        var list = new List<MemberActivityDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new MemberActivityDto(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetFieldValue<DateOnly>(2),
                reader.GetString(3), reader.GetString(4), reader.GetFieldValue<DateTimeOffset>(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetDecimal(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10)));
        }

        return list;
    }

    public async Task<MigsAdvisoryDto> EvaluateMigsAdvisoryAsync(
        Guid memberId,
        decimal paidUpCbuBalance,
        int maxPastDueDays,
        CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        var member = await GetMemberSummaryByIdAsync(memberId, cancellationToken);
        var migsPolicy = await policyService.GetMigsPolicyAsync(cancellationToken);
        var yearStart = new DateOnly(clock.BusinessDate.Year, 1, 1);

        int seminarCount;
        await using (var cmd = unitOfWork.Connection.CreateCommand())
        {
            cmd.Transaction = unitOfWork.CurrentTransaction;
            cmd.CommandText = """
                SELECT COUNT(*)
                FROM membership.seminars_trainings
                WHERE member_id = @mid AND seminar_date >= @ystart;
                """;
            cmd.Parameters.AddWithValue("mid", memberId);
            cmd.Parameters.AddWithValue("ystart", yearStart);
            seminarCount = Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken));
        }

        bool attendedGa;
        await using (var gaCmd = unitOfWork.Connection.CreateCommand())
        {
            gaCmd.Transaction = unitOfWork.CurrentTransaction;
            gaCmd.CommandText = """
                SELECT EXISTS (
                    SELECT 1
                    FROM membership.member_activities
                    WHERE member_id = @mid
                      AND activity_date >= @ystart
                      AND (
                          activity_type ILIKE '%GENERAL ASSEMBLY%'
                          OR activity_type = 'GA'
                          OR description ILIKE '%GENERAL ASSEMBLY%'
                      )
                );
                """;
            gaCmd.Parameters.AddWithValue("mid", memberId);
            gaCmd.Parameters.AddWithValue("ystart", yearStart);
            attendedGa = (bool)(await gaCmd.ExecuteScalarAsync(cancellationToken) ?? false);
        }

        return MemberPrivacyAndMigsDomain.EvaluateMigs(
            member.Id,
            member.MemberCode,
            member.MembershipStatus,
            seminarCount,
            paidUpCbuBalance,
            maxPastDueDays,
            migsPolicy,
            member.MembershipType,
            attendedGa);
    }

    public async Task<MemberDashboardStatsDto> GetDashboardStatsAsync(CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT COUNT(*),
                   COUNT(*) FILTER (WHERE membership_status = 'ACTIVE'),
                   COUNT(*) FILTER (WHERE membership_type = 'REGULAR'),
                   COUNT(*) FILTER (WHERE membership_type = 'ASSOCIATE'),
                   COUNT(*) FILTER (WHERE ncfrs_registered = TRUE),
                   COUNT(*) FILTER (WHERE is_coconut_farmer = TRUE),
                   COUNT(*) FILTER (WHERE is_rice_farmer = TRUE)
            FROM membership.members;
            """;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
        await r.ReadAsync(cancellationToken);
        return new MemberDashboardStatsDto(
            r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3),
            r.GetInt32(4), r.GetInt32(5), r.GetInt32(6));
    }

    public async Task<int> CountMembersAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.OpenAsync(cancellationToken);
        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = "SELECT COUNT(*) FROM membership.members;";
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken));
    }

    private static MemberSummaryDto ReadSummary(NpgsqlDataReader reader)
    {
        var fn = reader.GetString(2);
        var mn = reader.IsDBNull(3) ? null : reader.GetString(3);
        var ln = reader.GetString(4);
        var suf = reader.IsDBNull(5) ? null : reader.GetString(5);

        return new MemberSummaryDto(
            reader.GetGuid(0),
            reader.GetString(1),
            MemberPrivacyAndMigsDomain.ComposeFullName(fn, mn, ln, suf),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetFieldValue<DateOnly>(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            MemberPrivacyAndMigsDomain.MaskPhone(reader.IsDBNull(11) ? null : reader.GetString(11)),
            reader.GetBoolean(12),
            MemberPrivacyAndMigsDomain.MaskIdentifier(reader.IsDBNull(13) ? null : reader.GetString(13)),
            reader.GetBoolean(14),
            reader.GetBoolean(15),
            reader.IsDBNull(16) ? null : reader.GetDecimal(16));
    }
}
