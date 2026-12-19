using Ghost.Proxy.Certificates.Issuance;

namespace Ghost.Proxy.Middleware;

public sealed class AcmeHttp01ChallengeMiddleware
{
    private const string PathPrefix = "/.well-known/acme-challenge/";

    private readonly RequestDelegate _next;
    private readonly IHttp01ChallengeStore _store;
    private readonly ILogger<AcmeHttp01ChallengeMiddleware> _logger;

    public AcmeHttp01ChallengeMiddleware(
        RequestDelegate next,
        IHttp01ChallengeStore store,
        ILogger<AcmeHttp01ChallengeMiddleware> logger)
    {
        _next = next;
        _store = store;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (HttpMethods.IsGet(context.Request.Method) &&
            context.Request.Path.StartsWithSegments(PathPrefix))
        {
            var path = context.Request.Path.Value ?? string.Empty;
            var token = path[PathPrefix.Length..].Trim('/');

            if (token.Length > 0 && _store.TryGet(token) is { } keyAuthorization)
            {
                _logger.LogInformation("Served HTTP-01 challenge for token {Token}.", token);
                context.Response.ContentType = "text/plain";
                await context.Response.WriteAsync(keyAuthorization, context.RequestAborted);
                return;
            }

            _logger.LogWarning("HTTP-01 challenge requested for unknown token {Token}.", token);
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        await _next(context);
    }
}