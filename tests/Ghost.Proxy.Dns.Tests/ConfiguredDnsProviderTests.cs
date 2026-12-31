using Ghost.Proxy.Core.Dns;
using Ghost.Proxy.Core.Persistence;
using Ghost.Proxy.Core.Settings;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static Ghost.Proxy.Dns.Tests.TestHttp;

namespace Ghost.Proxy.Dns.Tests;

public class ConfiguredDnsProviderTests : IDisposable
{
    private const string RecordName = "_acme-challenge.example.com";

    private readonly string _dbPath;
    private readonly TestDbContextFactory _factory;
    private readonly DnsSettingsService _settings;

    public ConfiguredDnsProviderTests()
    {
        _dbPath = TestDatabase.CreatePath("ghost-proxy-configured-dns-tests");
        var options = new DbContextOptionsBuilder<GhostProxyDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;

        _factory = new TestDbContextFactory(options);
        using var db = _factory.CreateDbContext();
        db.Database.EnsureCreated();

        _settings = new DnsSettingsService(_factory, new EphemeralDataProtectionProvider(), NullLogger<DnsSettingsService>.Instance);
    }

    public void Dispose() => TestDatabase.Delete(_dbPath);

    [Fact]
    public async Task SetTxtRecords_WhenNoSettingsSaved_ThrowsWithGuidance()
    {
        var handler = new FakeHttpMessageHandler(_ => Json("""{"status":"ok"}"""));
        var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.SetTxtRecordsAsync(RecordName, ["abc123"]));

        Assert.Contains("No DNS provider is configured", exception.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task SetTxtRecords_WhenTechnitiumConfigured_SendsTechnitiumRequest()
    {
        var handler = new FakeHttpMessageHandler(_ => Json("""{"status":"ok","response":{}}"""));
        await _settings.SaveAsync(new DnsSettings
        {
            Provider = DnsProviderType.Technitium,
            TechnitiumServerUrl = "http://technitium.test",
            TechnitiumToken = "t-token",
            Zone = "example.com",
        });

        var provider = CreateProvider(handler);
        await provider.SetTxtRecordsAsync(RecordName, ["abc123"]);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("/api/zones/records/add", request.RequestUri!.AbsolutePath);
        Assert.Equal("Bearer t-token", request.Headers.Authorization?.ToString());
        AssertQuery(request, "zone", "example.com");
    }

    [Fact]
    public async Task SetTxtRecords_WhenCloudflareConfigured_SendsCloudflareRequest()
    {
        var handler = new FakeHttpMessageHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/batch", StringComparison.Ordinal)
                ? Json("""{"success":true,"result":[]}""")
                : Json("""{"success":true,"result":[]}"""));

        await _settings.SaveAsync(new DnsSettings
        {
            Provider = DnsProviderType.Cloudflare,
            CloudflareToken = "cf-token",
            CloudflareZoneId = "zone123",
        });

        var provider = CreateProvider(handler);
        await provider.SetTxtRecordsAsync(RecordName, ["abc123"]);

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("/client/v4/zones/zone123/dns_records", handler.Requests[0].RequestUri!.AbsolutePath);
        Assert.Equal("Bearer cf-token", handler.Requests[0].Headers.Authorization?.ToString());
        Assert.Equal("https://api.cloudflare.com/client/v4/zones/zone123/dns_records/batch", handler.Requests[1].RequestUri!.ToString());
    }

    [Fact]
    public async Task SetTxtRecords_WhenTechnitiumServerUrlMissing_Throws()
    {
        var handler = new FakeHttpMessageHandler(_ => Json("""{"status":"ok"}"""));
        await _settings.SaveAsync(new DnsSettings
        {
            Provider = DnsProviderType.Technitium,
            TechnitiumToken = "t-token",
        });

        var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.SetTxtRecordsAsync(RecordName, ["abc123"]));

        Assert.Contains("server URL", exception.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task SetTxtRecords_WhenTechnitiumServerUrlInvalid_Throws()
    {
        var handler = new FakeHttpMessageHandler(_ => Json("""{"status":"ok"}"""));
        await _settings.SaveAsync(new DnsSettings
        {
            Provider = DnsProviderType.Technitium,
            TechnitiumServerUrl = "not-a-valid-url",
            TechnitiumToken = "t-token",
        });

        var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.SetTxtRecordsAsync(RecordName, ["abc123"]));

        Assert.Contains("not a valid Technitium server URL", exception.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task SetTxtRecords_WhenSettingsChange_ProviderIsRebuilt()
    {
        var handler = new FakeHttpMessageHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/batch", StringComparison.Ordinal)
                ? Json("""{"success":true,"result":[]}""")
                : Json("""{"status":"ok","response":{}}"""));

        await _settings.SaveAsync(new DnsSettings
        {
            Provider = DnsProviderType.Technitium,
            TechnitiumServerUrl = "http://technitium.test",
            TechnitiumToken = "t-token",
        });

        var provider = CreateProvider(handler);
        await provider.SetTxtRecordsAsync(RecordName, ["abc123"]);
        Assert.Equal("/api/zones/records/add", handler.Requests[0].RequestUri!.AbsolutePath);

        await _settings.SaveAsync(new DnsSettings
        {
            Provider = DnsProviderType.Cloudflare,
            CloudflareToken = "cf-token",
            CloudflareZoneId = "zone123",
        });

        await provider.SetTxtRecordsAsync(RecordName, ["def456"]);

        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal("/client/v4/zones/zone123/dns_records", handler.Requests[1].RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task SetTxtRecords_WhenSettingsUnchanged_ProviderInstanceIsReused()
    {
        // User/password credentials make the Technitium provider create (and cache) a token on
        // first use — if the provider instance were rebuilt between calls, createToken would
        // run again.
        var handler = new FakeHttpMessageHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("createToken", StringComparison.Ordinal)
                ? Json("""{"username":"admin","tokenName":"Ghost.Proxy","token":"generated-token","status":"ok"}""")
                : Json("""{"status":"ok","response":{}}"""));

        await _settings.SaveAsync(new DnsSettings
        {
            Provider = DnsProviderType.Technitium,
            TechnitiumServerUrl = "http://technitium.test",
            TechnitiumUser = "admin",
            TechnitiumPassword = "secret",
        });

        var provider = CreateProvider(handler);
        await provider.SetTxtRecordsAsync(RecordName, ["first"]);
        await provider.SetTxtRecordsAsync(RecordName, ["second"]);

        Assert.Equal(3, handler.Requests.Count);
        Assert.Single(handler.Requests, request => request.RequestUri!.AbsolutePath.EndsWith("createToken", StringComparison.Ordinal));
    }

    [Fact]
    public void AddGhostProxyDns_RegistersConfiguredProviderForDnsOperations()
    {
        var services = new ServiceCollection();

        services.AddGhostProxyDns();

        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(ConfiguredDnsProvider));
        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(IDnsProvider) && descriptor.ImplementationFactory is not null);
        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(IDnsRecordManager) && descriptor.ImplementationFactory is not null);
        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IHttpClientFactory));
    }

    private ConfiguredDnsProvider CreateProvider(HttpMessageHandler handler) =>
        new(_settings, new FakeHttpClientFactory(handler), NullLoggerFactory.Instance);
}