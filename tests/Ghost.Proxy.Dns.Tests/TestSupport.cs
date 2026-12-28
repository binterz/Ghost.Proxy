using System.Net;
using System.Text;
using Ghost.Proxy.Core.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ghost.Proxy.Dns.Tests;

internal sealed class TestDbContextFactory(DbContextOptions<GhostProxyDbContext> options) : IDbContextFactory<GhostProxyDbContext>
{
    public GhostProxyDbContext CreateDbContext() => new(options);

    public Task<GhostProxyDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new GhostProxyDbContext(options));
}

internal static class TestDatabase
{
    public static string CreatePath(string prefix) =>
        Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}.db");

    public static void Delete(string dbPath)
    {
        foreach (var path in new[] { dbPath, $"{dbPath}-shm", $"{dbPath}-wal" })
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }
}

internal sealed class FakeHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];

    public List<string> RequestBodies { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        RequestBodies.Add(request.Content is null
            ? string.Empty
            : await request.Content.ReadAsStringAsync(cancellationToken));
        return responder(request);
    }
}

internal sealed class FakeHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler);
}

internal static class TestHttp
{
    public static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };

    public static void AssertQuery(HttpRequestMessage request, string key, string expected)
    {
        var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
        Assert.Equal(expected, query[key]);
    }
}