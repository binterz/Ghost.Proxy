using System.Net;
using System.Text.Json;
using Ghost.Proxy.Core.Dns;
using Ghost.Proxy.Dns.Cloudflare;
using Microsoft.Extensions.Logging.Abstractions;
using static Ghost.Proxy.Dns.Tests.TestHttp;

namespace Ghost.Proxy.Dns.Tests;

public class CloudflareDnsProviderTests
{
    private const string RecordName = "_acme-challenge.example.com";

    [Fact]
    public async Task ListRecords_FetchesEveryPageAndMarksSupportedTypes()
    {
        var handler = new FakeHttpMessageHandler(request =>
            TestHttp.Json(request.RequestUri!.Query.EndsWith("page=1", StringComparison.Ordinal)
                ? """{"success":true,"result":[{"id":"a1","name":"www.example.com","type":"A","content":"192.0.2.1","ttl":300,"proxied":true}],"result_info":{"total_pages":2}}"""
                : """{"success":true,"result":[{"id":"mx1","name":"example.com","type":"MX","content":"mail.example.com","ttl":3600,"priority":10},{"id":"soa1","name":"example.com","type":"SOA","content":"ns.example.com","ttl":3600}],"result_info":{"total_pages":2}}"""));
        var provider = CreateProvider(handler, options =>
        {
            options.Token = "cf-token";
            options.ZoneId = "zone123";
        });

        var records = await provider.ListRecordsAsync();

        Assert.Equal(2, handler.Requests.Count);
        AssertQuery(handler.Requests[0], "per_page", "100");
        AssertQuery(handler.Requests[0], "page", "1");
        AssertQuery(handler.Requests[1], "page", "2");
        Assert.Collection(records,
            record =>
            {
                Assert.Equal("cf:zone123:a1", record.Id);
                Assert.Equal("192.0.2.1", record.Content);
                Assert.True(record.Proxied);
                Assert.True(record.IsEditable);
            },
            record =>
            {
                Assert.Equal(10, record.Priority);
                Assert.True(record.IsEditable);
            },
            record => Assert.False(record.IsEditable));
    }

    [Fact]
    public async Task UpdateRecord_TargetsSingleRecordAndPreservesCloudflareProxyState()
    {
        var handler = new FakeHttpMessageHandler(request =>
            request.Method == HttpMethod.Get
                ? Json("""{"success":true,"result":{"id":"rec1","name":"www.example.com","type":"A","content":"192.0.2.1","ttl":300,"proxied":true}}""")
                : Json("""{"success":true,"result":{"id":"rec1"}}"""));
        var provider = CreateProvider(handler, options =>
        {
            options.Token = "cf-token";
            options.ZoneId = "zone123";
        });

        await provider.UpdateRecordAsync("cf:zone123:rec1", new DnsRecordInput(
            "www.example.com", "A", "192.0.2.2", 120, null, null));

        Assert.Equal(HttpMethod.Get, handler.Requests[0].Method);
        Assert.Equal(HttpMethod.Patch, handler.Requests[1].Method);
        Assert.EndsWith("/zones/zone123/dns_records/rec1", handler.Requests[1].RequestUri!.AbsolutePath);
        using var body = JsonDocument.Parse(handler.RequestBodies[1]);
        Assert.Equal("192.0.2.2", body.RootElement.GetProperty("content").GetString());
        Assert.True(body.RootElement.GetProperty("proxied").GetBoolean());
        Assert.Equal(120, body.RootElement.GetProperty("ttl").GetInt32());
    }

    [Fact]
    public async Task CreateRecord_MxIncludesPriority()
    {
        var handler = new FakeHttpMessageHandler(_ => Json("""{"success":true,"result":{"id":"mx1"}}"""));
        var provider = CreateProvider(handler, options =>
        {
            options.Token = "cf-token";
            options.ZoneId = "zone123";
        });

        await provider.CreateRecordAsync(new DnsRecordInput("example.com", "MX", "mail.example.com", 3600, 20, null));

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        using var body = JsonDocument.Parse(handler.RequestBodies[0]);
        Assert.Equal("MX", body.RootElement.GetProperty("type").GetString());
        Assert.Equal(20, body.RootElement.GetProperty("priority").GetInt32());
    }

    [Fact]
    public async Task DeleteRecord_UsesOnlyTheSelectedCloudflareRecordId()
    {
        var handler = new FakeHttpMessageHandler(request =>
            request.Method == HttpMethod.Get
                ? Json("""{"success":true,"result":{"id":"rec2","name":"www.example.com","type":"A","content":"192.0.2.2","ttl":300,"proxied":false}}""")
                : Json("""{"success":true,"result":{"id":"rec2"}}"""));
        var provider = CreateProvider(handler, options =>
        {
            options.Token = "cf-token";
            options.ZoneId = "zone123";
        });

        await provider.DeleteRecordAsync("cf:zone123:rec2");

        Assert.Equal(HttpMethod.Get, handler.Requests[0].Method);
        Assert.Equal(HttpMethod.Delete, handler.Requests[1].Method);
        Assert.EndsWith("/zones/zone123/dns_records/rec2", handler.Requests[1].RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task UpdateRecord_WhenZoneScopeChanged_RejectsStaleRecordId()
    {
        var handler = new FakeHttpMessageHandler(_ => Json("""{"success":true,"result":{}}"""));
        var provider = CreateProvider(handler, options =>
        {
            options.Token = "cf-token";
            options.ZoneId = "zone123";
        });

        await Assert.ThrowsAsync<CloudflareDnsException>(() => provider.UpdateRecordAsync(
            "cf:other-zone:rec1",
            new DnsRecordInput("www.example.com", "A", "192.0.2.2", 120, null, false)));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task SetTxtRecords_WhenRecordsExist_ReplacesThemViaBatch()
    {
        var handler = new FakeHttpMessageHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/batch", StringComparison.Ordinal)
                ? Json("""{"success":true,"result":[]}""")
                : Json("""{"success":true,"result":[{"id":"rec1","content":"old1"},{"id":"rec2","content":"old2"}]}"""));

        var provider = CreateProvider(handler, options =>
        {
            options.Token = "cf-token";
            options.ZoneId = "zone123";
        });

        await provider.SetTxtRecordsAsync(RecordName, ["abc123"]);

        Assert.Equal(2, handler.Requests.Count);

        var list = handler.Requests[0];
        Assert.Equal(HttpMethod.Get, list.Method);
        Assert.Equal("/client/v4/zones/zone123/dns_records", list.RequestUri!.AbsolutePath);
        AssertQuery(list, "name", RecordName);
        AssertQuery(list, "type", "TXT");
        Assert.Equal("Bearer cf-token", list.Headers.Authorization?.ToString());

        var batch = handler.Requests[1];
        Assert.Equal(HttpMethod.Post, batch.Method);
        Assert.Equal("/client/v4/zones/zone123/dns_records/batch", batch.RequestUri!.AbsolutePath);
        Assert.Equal("Bearer cf-token", batch.Headers.Authorization?.ToString());

        using var body = JsonDocument.Parse(handler.RequestBodies[1]);
        var deletes = body.RootElement.GetProperty("deletes").EnumerateArray()
            .Select(element => element.GetProperty("id").GetString())
            .ToList();
        Assert.Equal(new[] { "rec1", "rec2" }, deletes);

        var post = Assert.Single(body.RootElement.GetProperty("posts").EnumerateArray());
        Assert.Equal(RecordName, post.GetProperty("name").GetString());
        Assert.Equal("TXT", post.GetProperty("type").GetString());
        Assert.Equal("abc123", post.GetProperty("content").GetString());
        Assert.Equal(1, post.GetProperty("ttl").GetInt32());
    }

    [Fact]
    public async Task SetTxtRecords_WhenNoRecordsExist_OmitsDeletesAndPostsAllValues()
    {
        var handler = new FakeHttpMessageHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/batch", StringComparison.Ordinal)
                ? Json("""{"success":true,"result":[]}""")
                : Json("""{"success":true,"result":[]}"""));

        var provider = CreateProvider(handler, options =>
        {
            options.Token = "cf-token";
            options.ZoneId = "zone123";
        });

        await provider.SetTxtRecordsAsync(RecordName, ["first", "second"]);

        Assert.Equal(2, handler.Requests.Count);

        using var body = JsonDocument.Parse(handler.RequestBodies[1]);
        Assert.False(body.RootElement.TryGetProperty("deletes", out _));

        var posts = body.RootElement.GetProperty("posts").EnumerateArray()
            .Select(element => element.GetProperty("content").GetString())
            .ToList();
        Assert.Equal(new[] { "first", "second" }, posts);
    }

    [Fact]
    public async Task SetTxtRecords_WhenTtlConfigured_SendsIt()
    {
        var handler = new FakeHttpMessageHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/batch", StringComparison.Ordinal)
                ? Json("""{"success":true,"result":[]}""")
                : Json("""{"success":true,"result":[]}"""));

        var provider = CreateProvider(handler, options =>
        {
            options.Token = "cf-token";
            options.ZoneId = "zone123";
            options.TtlSeconds = 60;
        });

        await provider.SetTxtRecordsAsync(RecordName, ["abc123"]);

        using var body = JsonDocument.Parse(handler.RequestBodies[1]);
        var post = Assert.Single(body.RootElement.GetProperty("posts").EnumerateArray());
        Assert.Equal(60, post.GetProperty("ttl").GetInt32());
    }

    [Fact]
    public async Task SetTxtRecords_ResolvesZoneByName_AndCachesLookup()
    {
        var handler = new FakeHttpMessageHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            return path.EndsWith("/zones", StringComparison.Ordinal)
                ? Json("""{"success":true,"result":[{"id":"zone123","name":"example.com"}]}""")
                : Json("""{"success":true,"result":[]}""");
        });

        var provider = CreateProvider(handler, options =>
        {
            options.Token = "cf-token";
            options.Zone = "example.com";
        });

        await provider.SetTxtRecordsAsync(RecordName, ["abc123"]);
        await provider.SetTxtRecordsAsync(RecordName, ["def456"]);

        Assert.Equal(5, handler.Requests.Count);
        Assert.Single(handler.Requests, request => request.RequestUri!.AbsolutePath.EndsWith("/zones", StringComparison.Ordinal));

        var zoneLookup = handler.Requests[0];
        Assert.Equal(HttpMethod.Get, zoneLookup.Method);
        Assert.Equal("/client/v4/zones", zoneLookup.RequestUri!.AbsolutePath);
        AssertQuery(zoneLookup, "name", "example.com");

        Assert.Equal("/client/v4/zones/zone123/dns_records", handler.Requests[1].RequestUri!.AbsolutePath);
        Assert.Equal("/client/v4/zones/zone123/dns_records/batch", handler.Requests[4].RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task SetTxtRecords_WhenZoneLookupFindsNothing_Throws()
    {
        var handler = new FakeHttpMessageHandler(_ => Json("""{"success":true,"result":[]}"""));

        var provider = CreateProvider(handler, options =>
        {
            options.Token = "cf-token";
            options.Zone = "example.com";
        });

        var exception = await Assert.ThrowsAsync<CloudflareDnsException>(
            () => provider.SetTxtRecordsAsync(RecordName, ["abc123"]));

        Assert.Contains("was not found", exception.Message);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task SetTxtRecords_WhenNoZoneConfigured_ThrowsWithoutHttp()
    {
        var handler = new FakeHttpMessageHandler(_ => Json("""{"success":true,"result":[]}"""));

        var provider = CreateProvider(handler, options => options.Token = "cf-token");

        var exception = await Assert.ThrowsAsync<CloudflareDnsException>(
            () => provider.SetTxtRecordsAsync(RecordName, ["abc123"]));

        Assert.Contains("Zone or", exception.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task SetTxtRecords_WhenTokenMissing_ThrowsWithoutHttp()
    {
        var handler = new FakeHttpMessageHandler(_ => Json("""{"success":true,"result":[]}"""));

        var provider = CreateProvider(handler, options => options.ZoneId = "zone123");

        var exception = await Assert.ThrowsAsync<CloudflareDnsException>(
            () => provider.SetTxtRecordsAsync(RecordName, ["abc123"]));

        Assert.Contains("token", exception.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task SetTxtRecords_WhenApiReportsFailure_ThrowsWithErrors()
    {
        var handler = new FakeHttpMessageHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/batch", StringComparison.Ordinal)
                ? Json("""{"success":false,"errors":[{"code":1003,"message":"record limit exceeded"}]}""")
                : Json("""{"success":true,"result":[]}"""));

        var provider = CreateProvider(handler, options =>
        {
            options.Token = "cf-token";
            options.ZoneId = "zone123";
        });

        var exception = await Assert.ThrowsAsync<CloudflareDnsException>(
            () => provider.SetTxtRecordsAsync(RecordName, ["abc123"]));

        Assert.Contains("record limit exceeded", exception.Message);
    }

    [Fact]
    public async Task SetTxtRecords_WhenHttpFails_Throws()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent("denied"),
        });

        var provider = CreateProvider(handler, options =>
        {
            options.Token = "cf-token";
            options.ZoneId = "zone123";
        });

        var exception = await Assert.ThrowsAsync<CloudflareDnsException>(
            () => provider.SetTxtRecordsAsync(RecordName, ["abc123"]));

        Assert.Contains("401", exception.Message);
    }

    [Fact]
    public async Task DeleteTxtRecords_DeletesOnlyMatchingValues()
    {
        var handler = new FakeHttpMessageHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/batch", StringComparison.Ordinal)
                ? Json("""{"success":true,"result":[]}""")
                : Json("""{"success":true,"result":[{"id":"rec1","content":"abc123"},{"id":"rec2","content":"\"quoted\""},{"id":"rec3","content":"other"}]}"""));

        var provider = CreateProvider(handler, options =>
        {
            options.Token = "cf-token";
            options.ZoneId = "zone123";
        });

        await provider.DeleteTxtRecordsAsync(RecordName, ["abc123", "quoted"]);

        Assert.Equal(2, handler.Requests.Count);

        using var body = JsonDocument.Parse(handler.RequestBodies[1]);
        var deletes = body.RootElement.GetProperty("deletes").EnumerateArray()
            .Select(element => element.GetProperty("id").GetString())
            .ToList();
        Assert.Equal(new[] { "rec1", "rec2" }, deletes);
        Assert.False(body.RootElement.TryGetProperty("posts", out _));
    }

    [Fact]
    public async Task DeleteTxtRecords_WhenNoMatches_SkipsBatch()
    {
        var handler = new FakeHttpMessageHandler(_ =>
            Json("""{"success":true,"result":[{"id":"rec1","content":"other"}]}"""));

        var provider = CreateProvider(handler, options =>
        {
            options.Token = "cf-token";
            options.ZoneId = "zone123";
        });

        await provider.DeleteTxtRecordsAsync(RecordName, ["abc123"]);

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task SetTxtRecords_WhenRecordNameEmpty_Throws()
    {
        var handler = new FakeHttpMessageHandler(_ => Json("""{"success":true,"result":[]}"""));

        var provider = CreateProvider(handler, options =>
        {
            options.Token = "cf-token";
            options.ZoneId = "zone123";
        });

        await Assert.ThrowsAsync<ArgumentException>(
            () => provider.SetTxtRecordsAsync(" ", ["abc123"]));

        Assert.Empty(handler.Requests);
    }

    private static CloudflareDnsProvider CreateProvider(
        HttpMessageHandler handler,
        Action<CloudflareOptions> configure)
    {
        var options = new CloudflareOptions();
        configure(options);

        var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://api.cloudflare.test/client/v4/"),
        };

        return new CloudflareDnsProvider(
            httpClient,
            options,
            NullLogger<CloudflareDnsProvider>.Instance);
    }
}