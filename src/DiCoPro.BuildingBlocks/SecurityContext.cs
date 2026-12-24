namespace DiCoPro.BuildingBlocks;

public static class CooperativeRoles
{
    public const string Cashier = "Cashier";
    public const string SalesClerk = "SalesClerk";
    public const string LoanOfficer = "LoanOfficer";
    public const string Bookkeeper = "Bookkeeper";
    public const string BranchHead = "BranchHead";
    public const string AuditOversight = "AuditOversight";
    public const string SystemAdmin = "SystemAdmin";

    public static readonly IReadOnlyList<string> All =
    [
        Cashier,
        SalesClerk,
        LoanOfficer,
        Bookkeeper,
        BranchHead,
        AuditOversight,
        SystemAdmin
    ];
}

public sealed record AuthenticatedActor(
    Guid UserId,
    string Username,
    string FullName,
    string Role,
    Guid SessionId,
    bool MustChangePassword = false,
    bool MfaEnabled = false)
{
    public bool IsInRole(params string[] roles) =>
        roles.Any(r => string.Equals(r, Role, StringComparison.OrdinalIgnoreCase));
}

public interface IActorContext
{
    AuthenticatedActor? Current { get; }
    AuthenticatedActor RequireAuthenticated();
    AuthenticatedActor RequireRole(params string[] allowedRoles);
    void SetActor(AuthenticatedActor? actor);
}

public sealed class ScopedActorContext : IActorContext
{
    public AuthenticatedActor? Current { get; private set; }

    public AuthenticatedActor RequireAuthenticated() =>
        Current ?? throw new UnauthorizedAccessException("Authentication is required.");

    public AuthenticatedActor RequireRole(params string[] allowedRoles)
    {
        var actor = RequireAuthenticated();
        if (!actor.IsInRole(allowedRoles))
        {
            throw new ForbiddenOperationException(
                $"Role '{actor.Role}' is not authorized. Allowed roles: {string.Join(", ", allowedRoles)}.");
        }

        return actor;
    }

    public void SetActor(AuthenticatedActor? actor) => Current = actor;
}

public sealed class ForbiddenOperationException(string message) : Exception(message);

public sealed class DomainRuleException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class ConflictOperationException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class MfaChallengeRequiredException(string message) : Exception(message);

public sealed class NotFoundDomainException(string message) : Exception(message);
