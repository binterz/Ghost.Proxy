using System.Net;
using System.Text;
using Ghost.Proxy.Core.Persistence;
using Ghost.Proxy.Core.Settings;
using Ghost.Proxy.Dns.Technitium;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ghost.Proxy.Dns.Tests;

public class TechnitiumDnsProviderTests : IDisposable
{
    private const string TokenName = "Ghost.Proxy";

    private readonly string _dbPath;
    private readonly TestDbContextFactory _factory;

    public TechnitiumDnsProviderTests()
    {
        _dbPath = TestDatabase.CreatePath("ghost-proxy-dns-tests");
        var options = new DbContextOptionsBuilder<GhostProxyDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;

        _factory = new TestDbContextFactory(options);
        using var db = _factory.CreateDbContext();
        db.Database.EnsureCreated();
    }

    public void Dispose() => TestDatabase.Delete(_dbPath);

    [Fact]
    public async Task SetTxtRecords_SingleValue_SendsAddWithOverwriteAndText()
    {
        var handler = new FakeHttpMessageHandler(_ => Json("""{"status":"ok","response":{}}"""));
        var provider = CreateProvider(handler, options => options.Token = "test-token");

        await provider.SetTxtRecordsAsync("_acme-challenge.example.com", ["abc123"]);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/api/zones/records/add", request.RequestUri!.AbsolutePath);
        AssertQuery(request, "domain", "_acme-challenge.example.com");
        AssertQuery(request, "type", "TXT");
        AssertQuery(request, "overwrite", "true");
        AssertQuery(request, "text", "abc123");
        Assert.Equal("Bearer test-token", request.Headers.Authorization?.ToString());
    }

    [Fact]
    public async Task SetTxtRecords_MultipleValues_SendsCharacterStringsBase64()
    {
        var handler = new FakeHttpMessageHandler(_ => Json("""{"status":"ok","response":{}}"""));
        var provider = CreateProvider(handler, options => options.Token = "test-token");

        await provider.SetTxtRecordsAsync("_acme-challenge.example.com", ["first", "second"]);

        var request = Assert.Single(handler.Requests);
        var expected = string.Join(',', new[] { "first", "second" }.Select(value => Convert.ToBase64String(Encoding.UTF8.GetBytes(value))));
        AssertQuery(request, "characterStringsBase64", expected);
        Assert.DoesNotContain("text=", request.RequestUri!.Query);
    }

    [Fact]
    public async Task SetTxtRecords_WhenZoneConfigured_IncludesZoneParameter()
    {
        var handler = new FakeHttpMessageHandler(_ => Json("""{"status":"ok","response":{}}"""));
        var provider = CreateProvider(handler, options =>
        {
            options.Token = "test-token";
            options.Zone = "example.com";
            options.TtlSeconds = 60;
        });

        await provider.SetTxtRecordsAsync("_acme-challenge.example.com", ["abc123"]);

        var request = Assert.Single(handler.Requests);
        AssertQuery(request, "zone", "example.com");
        AssertQuery(request, "ttl", "60");
    }

    [Fact]
    public async Task SetTxtRecords_WhenSettingsOverrideZoneAndTtl_UsesOverride()
    {
        var handler = new FakeHttpMessageHandler(_ => Json("""{"status":"ok","response":{}}"""));
        var provider = CreateProvider(handler, options =>
        {
            options.Token = "test-token";
            options.Zone = "config.example.com";
            options.TtlSeconds = 60;
        });

        await new SettingsService(_factory, NullLogger<SettingsService>.Instance).SaveAsync(new AppSettings
        {
            Dns01Zone = "override.example.com",
            Dns01TtlSeconds = 120,
        });

        await provider.SetTxtRecordsAsync("_acme-challenge.example.com", ["abc123"]);

        var request = Assert.Single(handler.Requests);
        AssertQuery(request, "zone", "override.example.com");
        AssertQuery(request, "ttl", "120");
    }

    [Fact]
    public async Task DeleteTxtRecords_SendsOneCallPerValue()
    {
        var handler = new FakeHttpMessageHandler(_ => Json("""{"status":"ok","response":{}}"""));
        var provider = CreateProvider(handler, options => options.Token = "test-token");

        await provider.DeleteTxtRecordsAsync("_acme-challenge.example.com", ["first", "second"]);

        Assert.Equal(2, handler.Requests.Count);
        foreach (var (request, expected) in handler.Requests.Zip(new[] { "first", "second" }))
        {
            Assert.Equal("/api/zones/records/delete", request.RequestUri!.AbsolutePath);
            AssertQuery(request, "domain", "_acme-challenge.example.com");
            AssertQuery(request, "type", "TXT");
            AssertQuery(request, "text", expected);
        }
    }

    [Fact]
    public async Task SetTxtRecords_WhenApiReturnsError_ThrowsWithMessage()
    {
        var handler = new FakeHttpMessageHandler(_ => Json("""{"status":"error","errorMessage":"zone not found"}"""));
        var provider = CreateProvider(handler, options => options.Token = "test-token");

        var exception = await Assert.ThrowsAsync<TechnitiumDnsException>(
            () => provider.SetTxtRecordsAsync("_acme-challenge.example.com", ["abc123"]));

        Assert.Contains("zone not found", exception.Message);
    }

    [Fact]
    public async Task SetTxtRecords_WhenHttpFails_Throws()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent("denied"),
        });
        var provider = CreateProvider(handler, options => options.Token = "test-token");

        await Assert.ThrowsAsync<TechnitiumDnsException>(
            () => provider.SetTxtRecordsAsync("_acme-challenge.example.com", ["abc123"]));
    }

    [Fact]
    public async Task SetTxtRecords_WhenUserAndPasswordConfigured_CreatesAndCachesToken()
    {
        var handler = new FakeHttpMessageHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("createToken", StringComparison.Ordinal)
                ? Json("""{"username":"admin","tokenName":"Ghost.Proxy","token":"generated-token","status":"ok"}""")
                : Json("""{"status":"ok","response":{}}"""));

        var provider = CreateProvider(handler, options =>
        {
            options.User = "admin";
            options.Password = "secret";
        });

        await provider.SetTxtRecordsAsync("_acme-challenge.example.com", ["first"]);
        await provider.SetTxtRecordsAsync("_acme-challenge.example.com", ["second"]);

        Assert.Equal(3, handler.Requests.Count);

        var tokenRequest = handler.Requests[0];
        Assert.Equal("/api/user/createToken", tokenRequest.RequestUri!.AbsolutePath);
        AssertQuery(tokenRequest, "user", "admin");
        AssertQuery(tokenRequest, "pass", "secret");
        AssertQuery(tokenRequest, "tokenName", TokenName);
        Assert.Null(tokenRequest.Headers.Authorization);

        Assert.Equal("Bearer generated-token", handler.Requests[1].Headers.Authorization?.ToString());
        Assert.Equal("Bearer generated-token", handler.Requests[2].Headers.Authorization?.ToString());
    }

    [Fact]
    public async Task SetTxtRecords_WhenNoCredentials_Throws()
    {
        var handler = new FakeHttpMessageHandler(_ => Json("""{"status":"ok","response":{}}"""));
        var provider = CreateProvider(handler, _ => { });

        await Assert.ThrowsAsync<TechnitiumDnsException>(
            () => provider.SetTxtRecordsAsync("_acme-challenge.example.com", ["abc123"]));
    }

    [Fact]
    public async Task SetTxtRecords_WhenRecordNameEmpty_Throws()
    {
        var handler = new FakeHttpMessageHandler(_ => Json("""{"status":"ok","response":{}}"""));
        var provider = CreateProvider(handler, options => options.Token = "test-token");

        await Assert.ThrowsAsync<ArgumentException>(
            () => provider.SetTxtRecordsAsync(" ", ["abc123"]));

        Assert.Empty(handler.Requests);
    }

    private TechnitiumDnsProvider CreateProvider(
        HttpMessageHandler handler,
        Action<TechnitiumOptions> configure)
    {
        var options = new TechnitiumOptions();
        configure(options);

        var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://technitium.test/api/"),
        };

        return new TechnitiumDnsProvider(
            httpClient,
            Options.Create(options),
            new SettingsService(_factory, NullLogger<SettingsService>.Instance),
            NullLogger<TechnitiumDnsProvider>.Instance);
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };

    private static void AssertQuery(HttpRequestMessage request, string key, string expected)
    {
        var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
        Assert.Equal(expected, query[key]);
    }

    private sealed class FakeHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(responder(request));
        }
    }
}