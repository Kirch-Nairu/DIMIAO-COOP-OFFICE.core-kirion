using DiCoPro.Modules.Membership.Contracts;
using DiCoPro.Modules.PolicyRules.Contracts;

namespace DiCoPro.Modules.Membership.Domain;

public static class MemberPrivacyAndMigsDomain
{
    public static string ComposeFullName(string firstName, string? middleName, string lastName, string? suffix)
    {
        var parts = new List<string> { lastName.Trim() + "," };
        parts.Add(firstName.Trim());
        if (!string.IsNullOrWhiteSpace(middleName))
        {
            parts.Add(middleName.Trim());
        }

        if (!string.IsNullOrWhiteSpace(suffix))
        {
            parts.Add(suffix.Trim());
        }

        return string.Join(' ', parts);
    }

    public static string? MaskPhone(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var clean = raw.Trim();
        if (clean.Length <= 4) return "****";
        var tail = clean[^4..];
        var prefix = clean.Length >= 6 ? clean[..2] : string.Empty;
        return $"{prefix}**-***-{tail}";
    }

    public static string? MaskIdentifier(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var clean = raw.Trim();
        if (clean.Length <= 4) return "****";
        return $"****-{clean[^4..]}";
    }

    public static string? MaskEmail(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var clean = raw.Trim();
        var at = clean.IndexOf('@');
        if (at <= 1) return "***@***";
        return $"{clean[0]}***{clean[at..]}";
    }

    public static string? MaskAddress(string? address, string? municipality, string? province)
    {
        if (string.IsNullOrWhiteSpace(address) && string.IsNullOrWhiteSpace(municipality) && string.IsNullOrWhiteSpace(province))
        {
            return null;
        }

        var loc = string.Join(", ", new[] { municipality?.Trim(), province?.Trim() }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return string.IsNullOrWhiteSpace(loc) ? "[Masked Address]" : $"[Street Masked], {loc}";
    }

    public static string? MaskPersonName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var clean = raw.Trim();
        var parenIdx = clean.IndexOf('(');
        var namePart = parenIdx > 0 ? clean[..parenIdx].Trim() : clean;
        var words = namePart.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var maskedName = string.Join(' ', words.Select(w => w.Length <= 1 ? "*" : $"{w[0]}***"));
        return parenIdx > 0 ? $"{maskedName} (****)" : maskedName;
    }

    public static string? MaskFarmLocation(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? null : "[Masked Farm Location]";

    public static MigsAdvisoryDto EvaluateMigs(
        Guid memberId,
        string memberCode,
        string membershipStatus,
        int seminarsAttendedCurrentYear,
        decimal paidUpCbuBalance,
        int maxPastDueDays,
        MigsPolicyPayload policy,
        string? membershipType = null,
        bool attendedGeneralAssemblyCurrentYear = false)
    {
        var findings = new List<string>();

        if (policy.RequireActiveMembership && !string.Equals(membershipStatus, MembershipStatuses.Active, StringComparison.OrdinalIgnoreCase))
        {
            findings.Add($"Membership status is '{membershipStatus}' (ACTIVE required).");
        }

        if (policy.RegularMembersOnly &&
            !string.IsNullOrWhiteSpace(membershipType) &&
            !string.Equals(membershipType, MembershipTypes.Regular, StringComparison.OrdinalIgnoreCase))
        {
            findings.Add($"Membership type is '{membershipType}' (REGULAR membership required for MIGS).");
        }

        if (paidUpCbuBalance < policy.MinimumPaidUpCbu)
        {
            findings.Add($"Paid-up CBU {paidUpCbuBalance:N2} is below minimum {policy.MinimumPaidUpCbu:N2}.");
        }

        if (maxPastDueDays > policy.MaxAllowedPastDueDays)
        {
            findings.Add($"Past-due days ({maxPastDueDays}) exceeds maximum allowed ({policy.MaxAllowedPastDueDays}).");
        }

        if (seminarsAttendedCurrentYear < policy.MinimumSeminarsPerYear)
        {
            findings.Add($"Seminars attended this year ({seminarsAttendedCurrentYear}) is below required minimum ({policy.MinimumSeminarsPerYear}).");
        }

        if (policy.RequireGeneralAssemblyAttendance && !attendedGeneralAssemblyCurrentYear)
        {
            findings.Add("General Assembly attendance is required this year (no GA activity recorded).");
        }

        var good = findings.Count == 0;
        return new MigsAdvisoryDto(
            memberId,
            memberCode,
            good,
            good ? "MIGS_GOOD_STANDING" : "MIGS_ADVISORY_REVIEW",
            seminarsAttendedCurrentYear,
            paidUpCbuBalance,
            maxPastDueDays,
            findings);
    }
}
