using System.Security.Cryptography;
using System.Text;
using DiCoPro.BuildingBlocks;
using DiCoPro.Modules.PlatformTenancy;
using DiCoPro.Modules.PlatformTenancy.Contracts;

namespace DiCoPro.Host.Infrastructure;

/// <summary>
/// Resolves local HttpOnly session cookies into IActorContext and enforces transactional Idempotency-Key
/// protection on mutating POST requests whenever an Idempotency-Key header is supplied.
/// </summary>
public sealed class SessionAndIdempotencyMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IPlatformTenancyService tenancy, IActorContext actorContext)
    {
        if (context.Request.Cookies.TryGetValue(PlatformTenancyModuleInstaller.SessionCookieName, out var token) &&
            !string.IsNullOrWhiteSpace(token))
        {
            var actor = await tenancy.ValidateSessionTokenAsync(token, context.RequestAborted);
            if (actor is not null)
            {
                actorContext.SetActor(actor);
            }
        }

        var idempotencyKey = context.Request.Headers["Idempotency-Key"].FirstOrDefault();
        if (HttpMethods.IsPost(context.Request.Method) &&
            !string.IsNullOrWhiteSpace(idempotencyKey) &&
            actorContext.Current is not null)
        {
            context.Request.EnableBuffering();
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8, leaveOpen: true);
            var rawBody = await reader.ReadToEndAsync(context.RequestAborted);
            context.Request.Body.Position = 0;

            var requestHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawBody))).ToLowerInvariant();
            var endpoint = context.Request.Path.Value ?? string.Empty;

            var replay = await tenancy.CheckIdempotencyAsync(
                idempotencyKey.Trim(),
                actorContext.Current.UserId,
                endpoint,
                requestHash,
                context.RequestAborted);

            if (replay.AlreadyProcessed && replay.StatusCode.HasValue && replay.ResponseBodyJson is not null)
            {
                context.Response.StatusCode = replay.StatusCode.Value;
                context.Response.ContentType = "application/json";
                context.Response.Headers["X-Idempotent-Replay"] = "true";
                await context.Response.WriteAsync(replay.ResponseBodyJson, context.RequestAborted);
                return;
            }

            var originalStream = context.Response.Body;
            await using var captureStream = new MemoryStream();
            context.Response.Body = captureStream;

            try
            {
                await next(context);
                captureStream.Position = 0;
                var responseText = await new StreamReader(captureStream, Encoding.UTF8).ReadToEndAsync(context.RequestAborted);

                if (context.Response.StatusCode is >= 200 and < 300 && !string.IsNullOrWhiteSpace(responseText))
                {
                    await tenancy.SaveIdempotencyResponseAsync(
                        idempotencyKey.Trim(),
                        actorContext.Current.UserId,
                        endpoint,
                        requestHash,
                        context.Response.StatusCode,
                        responseText,
                        context.RequestAborted);
                }

                captureStream.Position = 0;
                await captureStream.CopyToAsync(originalStream, context.RequestAborted);
            }
            finally
            {
                context.Response.Body = originalStream;
            }

            return;
        }

        await next(context);
    }
}
