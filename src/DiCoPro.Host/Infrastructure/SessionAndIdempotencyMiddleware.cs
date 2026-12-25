using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.PlatformTenancy;
using DiCoPro.Modules.PlatformTenancy.Contracts;

namespace DiCoPro.Host.Infrastructure;

/// <summary>
/// Fail-closed API security middleware:
/// 1. Resolves HttpOnly session cookie into IActorContext.
/// 2. Enforces Same-Origin protection on state-changing requests.
/// 3. Denies unauthenticated access to all /api/v1/* endpoints outside the explicit public allowlist.
/// 4. Enforces mandatory first-login password change when must_change_password == true.
/// 5. Enforces atomic, TOCTOU-free Idempotency-Key locking and replay (safe for both JSON and PDF responses)
///    and requires Idempotency-Key on all financial mutation POST endpoints.
/// </summary>
public sealed partial class SessionAndIdempotencyMiddleware(RequestDelegate next)
{
    private const string BinaryBase64Prefix = "base64:";

    public async Task InvokeAsync(HttpContext context, IPlatformTenancyService tenancy, IActorContext actorContext)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        var method = context.Request.Method;

        // 1. Same-Origin CSRF defense on mutating API calls when browser sends Origin header
        if (path.StartsWith("/api/v1", StringComparison.OrdinalIgnoreCase) &&
            (HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method)))
        {
            var origin = context.Request.Headers.Origin.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(origin) && Uri.TryCreate(origin, UriKind.Absolute, out var originUri))
            {
                var reqHost = context.Request.Host;
                var expectedPort = reqHost.Port ?? (context.Request.IsHttps ? 443 : 80);
                if (!string.Equals(originUri.Host, reqHost.Host, StringComparison.OrdinalIgnoreCase) ||
                    originUri.Port != expectedPort)
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(new
                    {
                        error = "CROSS_ORIGIN_FORBIDDEN",
                        message = "Cross-origin state-changing requests are not permitted on local office LAN."
                    }, context.RequestAborted);
                    return;
                }
            }
        }

        // 2. Resolve server-side session cookie
        if (context.Request.Cookies.TryGetValue(PlatformTenancyModuleInstaller.SessionCookieName, out var token) &&
            !string.IsNullOrWhiteSpace(token))
        {
            var actor = await tenancy.ValidateSessionTokenAsync(token, context.RequestAborted);
            if (actor is not null)
            {
                actorContext.SetActor(actor);
            }
        }

        // 3. Fail-closed authentication gate for /api/v1/*
        if (path.StartsWith("/api/v1", StringComparison.OrdinalIgnoreCase) && !IsPublicEndpoint(method, path))
        {
            if (actorContext.Current is null)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new
                {
                    error = "UNAUTHORIZED",
                    message = "Authentication is required."
                }, context.RequestAborted);
                return;
            }

            // 4. Mandatory password change enforcement
            if (actorContext.Current.MustChangePassword && !IsAllowedWhilePasswordChangeRequired(path))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new
                {
                    error = "PASSWORD_CHANGE_REQUIRED",
                    message = "You must change your temporary password via POST /api/v1/auth/change-password before accessing cooperative operations."
                }, context.RequestAborted);
                return;
            }
        }

        // 5. Mandatory Idempotency-Key check on financial mutation endpoints + atomic claim/replay
        var idempotencyKey = context.Request.Headers["Idempotency-Key"].FirstOrDefault()?.Trim();
        var requiresIdempotency = HttpMethods.IsPost(method) && IsFinancialMutationEndpoint(path);

        if (requiresIdempotency && string.IsNullOrWhiteSpace(idempotencyKey))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new
            {
                error = "IDEMPOTENCY_KEY_REQUIRED",
                message = "An Idempotency-Key header is required for financial mutation endpoints."
            }, context.RequestAborted);
            return;
        }

        if (HttpMethods.IsPost(method) &&
            !string.IsNullOrWhiteSpace(idempotencyKey) &&
            actorContext.Current is not null)
        {
            context.Request.EnableBuffering();
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8, leaveOpen: true);
            var rawBody = await reader.ReadToEndAsync(context.RequestAborted);
            context.Request.Body.Position = 0;

            var requestHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawBody))).ToLowerInvariant();
            var actorId = actorContext.Current.UserId;

            var claim = await tenancy.TryClaimIdempotencyAsync(
                idempotencyKey,
                actorId,
                path,
                requestHash,
                context.RequestAborted);

            switch (claim.Status)
            {
                case IdempotencyClaimStatus.PayloadMismatchConflict:
                    context.Response.StatusCode = StatusCodes.Status409Conflict;
                    await context.Response.WriteAsJsonAsync(new
                    {
                        error = "IDEMPOTENCY_KEY_REUSED_WITH_DIFFERENT_PAYLOAD",
                        message = "Idempotency-Key was already used with a different request payload."
                    }, context.RequestAborted);
                    return;

                case IdempotencyClaimStatus.InProgressConflict:
                    context.Response.StatusCode = StatusCodes.Status409Conflict;
                    await context.Response.WriteAsJsonAsync(new
                    {
                        error = "IDEMPOTENCY_REQUEST_IN_PROGRESS",
                        message = "A request with this Idempotency-Key is currently being processed. Wait and retry."
                    }, context.RequestAborted);
                    return;

                case IdempotencyClaimStatus.CompletedReplay:
                    context.Response.StatusCode = claim.ResponseStatusCode ?? StatusCodes.Status200OK;
                    context.Response.ContentType = claim.ResponseContentType ?? "application/json";
                    context.Response.Headers["X-Idempotent-Replay"] = "true";
                    var stored = claim.ResponseBodyText ?? string.Empty;
                    if (stored.StartsWith(BinaryBase64Prefix, StringComparison.Ordinal))
                    {
                        var bytes = Convert.FromBase64String(stored[BinaryBase64Prefix.Length..]);
                        await context.Response.Body.WriteAsync(bytes, context.RequestAborted);
                    }
                    else
                    {
                        await context.Response.WriteAsync(stored, context.RequestAborted);
                    }
                    return;
            }

            var originalStream = context.Response.Body;
            await using var captureStream = new MemoryStream();
            context.Response.Body = captureStream;

            try
            {
                await next(context);

                var bytes = captureStream.ToArray();
                var contentType = context.Response.ContentType ?? "application/json";
                if (context.Response.StatusCode is >= 200 and < 300)
                {
                    var serializedBody = IsTextContentType(contentType)
                        ? Encoding.UTF8.GetString(bytes)
                        : BinaryBase64Prefix + Convert.ToBase64String(bytes);

                    await tenancy.CompleteIdempotencyAsync(
                        idempotencyKey,
                        actorId,
                        path,
                        context.Response.StatusCode,
                        contentType,
                        serializedBody,
                        context.RequestAborted);
                }
                else
                {
                    await tenancy.ReleaseIdempotencyClaimAsync(idempotencyKey, actorId, path, context.RequestAborted);
                }

                await originalStream.WriteAsync(bytes, context.RequestAborted);
            }
            catch
            {
                await tenancy.ReleaseIdempotencyClaimAsync(idempotencyKey, actorId, path, context.RequestAborted);
                throw;
            }
            finally
            {
                context.Response.Body = originalStream;
            }

            return;
        }

        await next(context);
    }

    private static bool IsPublicEndpoint(string method, string path)
    {
        var p = path.TrimEnd('/');
        if (HttpMethods.IsGet(method) &&
            (p.Equals("/api/v1/health", StringComparison.OrdinalIgnoreCase) ||
             p.Equals("/api/v1/auth/status", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (HttpMethods.IsPost(method) &&
            (p.Equals("/api/v1/auth/bootstrap-admin", StringComparison.OrdinalIgnoreCase) ||
             p.Equals("/api/v1/auth/login", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    private static bool IsAllowedWhilePasswordChangeRequired(string path)
    {
        var p = path.TrimEnd('/');
        return p.Equals("/api/v1/auth/me", StringComparison.OrdinalIgnoreCase)
            || p.Equals("/api/v1/auth/logout", StringComparison.OrdinalIgnoreCase)
            || p.Equals("/api/v1/auth/change-password", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsFinancialMutationEndpoint(string path)
    {
        var p = path.TrimEnd('/');
        return FinancialMutationRegex().IsMatch(p);
    }

    private static bool IsTextContentType(string contentType) =>
        contentType.Contains("json", StringComparison.OrdinalIgnoreCase)
        || contentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^/api/v1/(treasury/(receipts|disbursements|disbursement-requests(/[0-9a-fA-F-]+/approve)?|transfers|transactions/[0-9a-fA-F-]+/(reverse-request|approve))|capital/(deposits|adjustments|debt-offset|withdrawals(/[0-9a-fA-F-]+/approve)?|entries/[0-9a-fA-F-]+/(reverse-request|approve))|loans(/([0-9a-fA-F-]+/(approve|release|payments(/[0-9a-fA-F-]+/(reverse-request|approve))?|restructure|write-off|early-payoff)|servicing/penalties/[0-9a-fA-F-]+/decide))?|commercial/invoices(/[0-9a-fA-F-]+/(settle|void-request|approve))?|accounting/(journals/(manual|[0-9a-fA-F-]+/(post|reverse))|periods/(close-request|[0-9a-fA-F-]+/approve)))$", RegexOptions.IgnoreCase)]
    private static partial Regex FinancialMutationRegex();
}
