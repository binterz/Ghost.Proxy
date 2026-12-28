using System.Net;
using System.Text.Json;
using Ghost.Proxy.Dns.Cloudflare;
using Microsoft.Extensions.Logging.Abstractions;
using static Ghost.Proxy.Dns.Tests.TestHttp;

namespace Ghost.Proxy.Dns.Tests;

public class CloudflareDnsProviderTests
{
    private const string RecordName = "_acme-challenge.example.com";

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