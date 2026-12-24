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
                     occupation, spouse_next_of_kin, created_at_utc, updated_at_utc)
                VALUES
                    (@id, @code, @fn, @mn, @ln, @suf,
                     @mtype, @mstat, @djoin, @bdate, @sex, @civil,
                     @addr, @mun, @prov, @phone, @email,
                     @ncfrs, @ncfrsno, @coco, @rice,
                     @farea, @floc, @econtact, @ephone,
                     @occ, @spouse, @now, @now);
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

    public async Task<IReadOnlyList<MemberSummaryDto>> ListMembersAsync(string? search, string? status, int limit, CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        await unitOfWork.OpenAsync(cancellationToken);

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT id, member_code, first_name, middle_name, last_name, suffix,
                   membership_type, membership_status, date_joined, municipality, province,
                   contact_number, ncfrs_registered, ncfrs_number,
                   is_coconut_farmer, is_rice_farmer, farm_area_hectares
            FROM membership.members
            WHERE (@status IS NULL OR membership_status = @status)
              AND (@search IS NULL OR member_code ILIKE @like OR first_name ILIKE @like OR last_name ILIKE @like)
            ORDER BY member_code ASC
            LIMIT @lim;
            """;
        var s = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        var st = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();
        cmd.Parameters.Add(new NpgsqlParameter("status", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)st ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("search", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)s ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("like", NpgsqlTypes.NpgsqlDbType.Text) { Value = s is null ? DBNull.Value : $"%{s}%" });
        cmd.Parameters.AddWithValue("lim", Math.Clamp(limit, 1, 1000));

        var list = new List<MemberSummaryDto>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(ReadSummary(reader));
        }

        return list;
    }

    public async Task<MemberProfileDto> GetMemberProfileAsync(
        Guid memberId,
        bool includeUnmaskedPii,
        string? piiAccessReason,
        CancellationToken cancellationToken)
    {
        actorContext.RequireAuthenticated();
        if (includeUnmaskedPii)
        {
            actorContext.RequireRole(
                CooperativeRoles.BranchHead,
                CooperativeRoles.LoanOfficer,
                CooperativeRoles.Bookkeeper,
                CooperativeRoles.AuditOversight,
                CooperativeRoles.SystemAdmin);

            if (string.IsNullOrWhiteSpace(piiAccessReason) || piiAccessReason.Trim().Length < 4)
            {
                throw new DomainRuleException(
                    "PII_ACCESS_REASON_REQUIRED",
                    "RA 10173 control: an explicit business reason (min 4 characters) is required to view unmasked member PII.");
            }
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
                       occupation, spouse_next_of_kin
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
                includeUnmaskedPii);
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
        CancellationToken cancellationToken)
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
                    (id, member_id, seminar_title, seminar_category, seminar_date, hours, venue, recorded_by_user_id, recorded_at_utc)
                VALUES
                    (@id, @mid, @title, @cat, @sdate, @hrs, @venue, @uid, @now);
                """;
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("mid", memberId);
            cmd.Parameters.AddWithValue("title", title.Trim());
            cmd.Parameters.AddWithValue("cat", cat);
            cmd.Parameters.AddWithValue("sdate", seminarDate);
            cmd.Parameters.AddWithValue("hrs", Math.Max(0m, hours));
            cmd.Parameters.AddWithValue("venue", (object?)venue?.Trim() ?? DBNull.Value);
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
            return new SeminarRecordDto(id, memberId, title.Trim(), cat, seminarDate, Math.Max(0m, hours), venue?.Trim(), now);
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
            SELECT id, member_id, seminar_title, seminar_category, seminar_date, hours, venue, recorded_at_utc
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
                reader.GetFieldValue<DateTimeOffset>(7)));
        }

        return list;
    }

    public async Task<MemberActivityDto> RecordActivityAsync(
        Guid memberId,
        DateOnly activityDate,
        string activityType,
        string description,
        CancellationToken cancellationToken)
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
                    (id, member_id, activity_date, activity_type, description, recorded_by_user_id, recorded_at_utc)
                VALUES
                    (@id, @mid, @adate, @atype, @desc, @uid, @now);
                """;
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("mid", memberId);
            cmd.Parameters.AddWithValue("adate", activityDate);
            cmd.Parameters.AddWithValue("atype", activityType.Trim().ToUpperInvariant());
            cmd.Parameters.AddWithValue("desc", description.Trim());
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
            return new MemberActivityDto(id, memberId, activityDate, activityType.Trim().ToUpperInvariant(), description.Trim(), now);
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
            SELECT id, member_id, activity_date, activity_type, description, recorded_at_utc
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
                reader.GetString(3), reader.GetString(4), reader.GetFieldValue<DateTimeOffset>(5)));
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

        await using var cmd = unitOfWork.Connection.CreateCommand();
        cmd.Transaction = unitOfWork.CurrentTransaction;
        cmd.CommandText = """
            SELECT COUNT(*)
            FROM membership.seminars_trainings
            WHERE member_id = @mid AND seminar_date >= @ystart;
            """;
        cmd.Parameters.AddWithValue("mid", memberId);
        cmd.Parameters.AddWithValue("ystart", yearStart);
        var seminarCount = Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken));

        return MemberPrivacyAndMigsDomain.EvaluateMigs(
            member.Id,
            member.MemberCode,
            member.MembershipStatus,
            seminarCount,
            paidUpCbuBalance,
            maxPastDueDays,
            migsPolicy);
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
