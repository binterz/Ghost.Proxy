using System.Net;
using System.Text;
using System.Text.Json;
using Ghost.Proxy.Core.Dns;
using Ghost.Proxy.Dns.Technitium;
using Microsoft.Extensions.Logging.Abstractions;
using static Ghost.Proxy.Dns.Tests.TestHttp;

namespace Ghost.Proxy.Dns.Tests;

public class TechnitiumDnsProviderTests
{
    private const string TokenName = "Ghost.Proxy";

    [Fact]
    public async Task ListRecords_ReadsConfiguredZoneAndMarksUnsupportedTypesReadOnly()
    {
        var handler = new FakeHttpMessageHandler(_ => Json("""{"status":"ok","response":{"response":{"records":[{"name":"www.example.com","type":"A","ttl":300,"rData":{"ipAddress":"192.0.2.1"}},{"name":"example.com","type":"MX","ttl":3600,"rData":{"exchange":"mail.example.com","preference":10}},{"name":"example.com","type":"SOA","ttl":3600,"rData":{"primaryNameServer":"ns.example.com"}}]}}}"""));
        var provider = CreateProvider(handler, options =>
        {
            options.Token = "test-token";
            options.Zone = "example.com";
        });

        var records = await provider.ListRecordsAsync();

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("/api/zones/records/get", request.RequestUri!.AbsolutePath);
        AssertQuery(request, "domain", "example.com");
        AssertQuery(request, "zone", "example.com");
        AssertQuery(request, "listZone", "true");
        Assert.Collection(records,
            record =>
            {
                Assert.Equal("192.0.2.1", record.Content);
                Assert.True(record.IsEditable);
            },
            record =>
            {
                Assert.Equal("mail.example.com", record.Content);
                Assert.Equal(10, record.Priority);
                Assert.True(record.IsEditable);
            },
            record => Assert.False(record.IsEditable));
    }

    [Fact]
    public async Task CreateRecord_MxIncludesExchangeAndPreferenceWithoutReplacingSet()
    {
        var handler = new FakeHttpMessageHandler(_ => Json("""{"status":"ok","response":{}}"""));
        var provider = CreateProvider(handler, options =>
        {
            options.Token = "test-token";
            options.Zone = "example.com";
        });

        await provider.CreateRecordAsync(new DnsRecordInput("example.com", "MX", "mail.example.com", 3600, 20, null));

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/api/zones/records/add", request.RequestUri!.AbsolutePath);
        AssertQuery(request, "exchange", "mail.example.com");
        AssertQuery(request, "preference", "20");
        AssertQuery(request, "overwrite", "false");
    }

    [Fact]
    public async Task UpdateRecord_TargetsExistingValueAndUpdatesOnlyThatRecord()
    {
        const string recordResponse = """{"status":"ok","response":{"records":[{"name":"www.example.com","type":"A","ttl":300,"rData":{"ipAddress":"192.0.2.1"}}]}}""";
        var handler = new FakeHttpMessageHandler(request => request.Method == HttpMethod.Get
            ? Json(recordResponse)
            : Json("""{"status":"ok","response":{}}"""));
        var provider = CreateProvider(handler, options =>
        {
            options.Token = "test-token";
            options.Zone = "example.com";
        });
        var existing = Assert.Single(await provider.ListRecordsAsync());

        await provider.UpdateRecordAsync(existing.Id, new DnsRecordInput(
            "www.example.com", "A", "192.0.2.2", 120, null, null));

        var update = handler.Requests[^1];
        Assert.Equal("/api/zones/records/update", update.RequestUri!.AbsolutePath);
        AssertQuery(update, "domain", "www.example.com");
        AssertQuery(update, "ipAddress", "192.0.2.1");
        AssertQuery(update, "newIpAddress", "192.0.2.2");
        AssertQuery(update, "ttl", "120");
        Assert.Equal("Bearer test-token", update.Headers.Authorization?.ToString());
    }

    [Theory]
    [InlineData("AAAA", "ipAddress", "newIpAddress", "2001:db8::1", "2001:db8::2")]
    [InlineData("CNAME", "cname", "newCname", "origin.example.com", "new-origin.example.com")]
    [InlineData("TXT", "text", "newText", "old-value", "new-value")]
    public async Task UpdateRecord_UsesTypeSpecificValueParameters(
        string type,
        string oldParameter,
        string newParameter,
        string oldContent,
        string newContent)
    {
        var recordResponse = JsonSerializer.Serialize(new
        {
            status = "ok",
            response = new
            {
                records = new[]
                {
                    new
                    {
                        name = "www.example.com",
                        type,
                        ttl = 300,
                        rData = new Dictionary<string, string> { [oldParameter] = oldContent },
                    },
                },
            },
        });
        var handler = new FakeHttpMessageHandler(request => request.Method == HttpMethod.Get
            ? Json(recordResponse)
            : Json("""{"status":"ok","response":{}}"""));
        var provider = CreateProvider(handler, options =>
        {
            options.Token = "test-token";
            options.Zone = "example.com";
        });
        var existing = Assert.Single(await provider.ListRecordsAsync());

        await provider.UpdateRecordAsync(existing.Id, new DnsRecordInput(
            "www.example.com", type, newContent, 120, null, null));

        AssertQuery(handler.Requests[^1], oldParameter, oldContent);
        AssertQuery(handler.Requests[^1], newParameter, newContent);
    }

    [Fact]
    public async Task UpdateRecord_MxUsesExchangeAndPreferenceParameters()
    {
        const string recordResponse = """{"status":"ok","response":{"records":[{"name":"example.com","type":"MX","ttl":3600,"rData":{"exchange":"mail.example.com","preference":10}}]}}""";
        var handler = new FakeHttpMessageHandler(request => request.Method == HttpMethod.Get
            ? Json(recordResponse)
            : Json("""{"status":"ok","response":{}}"""));
        var provider = CreateProvider(handler, options =>
        {
            options.Token = "test-token";
            options.Zone = "example.com";
        });
        var existing = Assert.Single(await provider.ListRecordsAsync());

        await provider.UpdateRecordAsync(existing.Id, new DnsRecordInput(
            "example.com", "MX", "new-mail.example.com", 120, 20, null));

        var update = handler.Requests[^1];
        AssertQuery(update, "exchange", "mail.example.com");
        AssertQuery(update, "preference", "10");
        AssertQuery(update, "newExchange", "new-mail.example.com");
        AssertQuery(update, "newPreference", "20");
    }

    [Fact]
    public async Task DeleteRecord_UsesExactRecordValueAndZone()
    {
        const string recordResponse = """{"status":"ok","response":{"records":[{"name":"_acme-challenge.example.com","type":"TXT","ttl":60,"rData":{"text":"challenge-value"}}]}}""";
        var handler = new FakeHttpMessageHandler(request => request.Method == HttpMethod.Get
            ? Json(recordResponse)
            : Json("""{"status":"ok","response":{}}"""));
        var provider = CreateProvider(handler, options =>
        {
            options.Token = "test-token";
            options.Zone = "example.com";
        });
        var existing = Assert.Single(await provider.ListRecordsAsync());

        await provider.DeleteRecordAsync(existing.Id);

        var delete = handler.Requests[^1];
        Assert.Equal("/api/zones/records/delete", delete.RequestUri!.AbsolutePath);
        AssertQuery(delete, "zone", "example.com");
        AssertQuery(delete, "domain", "_acme-challenge.example.com");
        AssertQuery(delete, "type", "TXT");
        AssertQuery(delete, "text", "challenge-value");
    }

    [Fact]
    public async Task ListRecords_RequiresConfiguredZone()
    {
        var handler = new FakeHttpMessageHandler(_ => Json("""{"status":"ok","response":{"records":[]}}"""));
        var provider = CreateProvider(handler, options => options.Token = "test-token");

        var exception = await Assert.ThrowsAsync<TechnitiumDnsException>(() => provider.ListRecordsAsync());

        Assert.Contains("zone must be configured", exception.Message);
        Assert.Empty(handler.Requests);
    }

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
    public async Task SetTxtRecords_WhenZoneAndTtlConfigured_IncludesZoneAndTtlParameters()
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

    private static TechnitiumDnsProvider CreateProvider(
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
            options,
            NullLogger<TechnitiumDnsProvider>.Instance);
    }
}