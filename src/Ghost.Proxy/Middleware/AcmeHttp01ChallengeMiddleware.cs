using Ghost.Proxy.Certificates.Issuance;

namespace Ghost.Proxy.Middleware;

public sealed class AcmeHttp01ChallengeMiddleware
{
    private const string PathPrefix = "/.well-known/acme-challenge/";

    private readonly RequestDelegate _next;
    private readonly IHttp01ChallengeStore _store;

    public AcmeHttp01ChallengeMiddleware(RequestDelegate next, IHttp01ChallengeStore store)
    {
        _next = next;
        _store = store;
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
                context.Response.ContentType = "text/plain";
                await context.Response.WriteAsync(keyAuthorization, context.RequestAborted);
                return;
            }

            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        await _next(context);
    }
}