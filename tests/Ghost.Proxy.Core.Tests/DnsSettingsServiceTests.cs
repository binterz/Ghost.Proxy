using Ghost.Proxy.Core.Dns;
using Ghost.Proxy.Core.Persistence;
using Ghost.Proxy.Core.Settings;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ghost.Proxy.Core.Tests;

public class DnsSettingsServiceTests : IDisposable
{
    private readonly string _dbPath;
    private readonly TestDbContextFactory _factory;
    private readonly DnsSettingsService _service;

    public DnsSettingsServiceTests()
    {
        _dbPath = TestDatabase.CreatePath("ghost-proxy-dns-settings-tests");
        var options = new DbContextOptionsBuilder<GhostProxyDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;

        _factory = new TestDbContextFactory(options);
        using var db = _factory.CreateDbContext();
        db.Database.EnsureCreated();

        _service = new DnsSettingsService(_factory, new EphemeralDataProtectionProvider(), NullLogger<DnsSettingsService>.Instance);
    }

    public void Dispose() => TestDatabase.Delete(_dbPath);

    [Fact]
    public async Task Get_WhenNothingSaved_ReturnsNull()
    {
        Assert.Null(await _service.GetAsync());
    }

    [Fact]
    public async Task Save_ThenGet_RoundTripsSettings()
    {
        await _service.SaveAsync(new DnsSettings
        {
            Provider = DnsProviderType.Cloudflare,
            TechnitiumServerUrl = null,
            CloudflareToken = "cf-token",
            CloudflareZoneId = "zone123",
            Zone = "example.com",
            TtlSeconds = 120,
        });

        var loaded = await _service.GetAsync();

        Assert.NotNull(loaded);
        Assert.Equal(DnsProviderType.Cloudflare, loaded!.Provider);
        Assert.Equal("cf-token", loaded.CloudflareToken);
        Assert.Equal("zone123", loaded.CloudflareZoneId);
        Assert.Equal("example.com", loaded.Zone);
        Assert.Equal(120, loaded.TtlSeconds);
    }

    [Fact]
    public async Task Secrets_AreEncryptedAtRest()
    {
        await _service.SaveAsync(new DnsSettings
        {
            Provider = DnsProviderType.Technitium,
            TechnitiumServerUrl = "https://dns.example.com:5380",
            TechnitiumToken = "super-secret-token",
            TechnitiumUser = "admin",
            TechnitiumPassword = "hunter2",
            Zone = "example.com",
        });

        await using var db = await _factory.CreateDbContextAsync();
        var stored = await db.DnsSettings.AsNoTracking().SingleAsync();

        Assert.NotEqual("super-secret-token", stored.TechnitiumToken);
        Assert.NotEqual("admin", stored.TechnitiumUser);
        Assert.NotEqual("hunter2", stored.TechnitiumPassword);
        Assert.StartsWith("CfDJ", stored.TechnitiumToken);
        Assert.StartsWith("CfDJ", stored.TechnitiumUser);
        Assert.StartsWith("CfDJ", stored.TechnitiumPassword);

        // Non-secret fields stay readable.
        Assert.Equal("https://dns.example.com:5380", stored.TechnitiumServerUrl);
        Assert.Equal("example.com", stored.Zone);

        var loaded = await _service.GetAsync();
        Assert.Equal("super-secret-token", loaded!.TechnitiumToken);
        Assert.Equal("admin", loaded.TechnitiumUser);
        Assert.Equal("hunter2", loaded.TechnitiumPassword);
    }

    [Fact]
    public async Task Get_WhenKeyRingDoesNotMatch_ThrowsWithGuidance()
    {
        await _service.SaveAsync(new DnsSettings
        {
            Provider = DnsProviderType.Cloudflare,
            CloudflareToken = "cf-token",
            CloudflareZoneId = "zone123",
        });

        var otherKeyRing = new DnsSettingsService(
            _factory,
            new EphemeralDataProtectionProvider(),
            NullLogger<DnsSettingsService>.Instance);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => otherKeyRing.GetAsync());

        Assert.Contains("could not be decrypted", exception.Message);
    }

    [Fact]
    public async Task Save_WhenRowExists_UpdatesInPlace()
    {
        await _service.SaveAsync(new DnsSettings { Provider = DnsProviderType.Technitium, TtlSeconds = 60 });
        await _service.SaveAsync(new DnsSettings { Provider = DnsProviderType.Cloudflare, TtlSeconds = 300 });

        var loaded = await _service.GetAsync();

        Assert.NotNull(loaded);
        Assert.Equal(DnsProviderType.Cloudflare, loaded!.Provider);
        Assert.Equal(300, loaded.TtlSeconds);

        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal(1, db.DnsSettings.Count());
    }

    [Fact]
    public async Task Clear_RemovesTheStoredRow()
    {
        await _service.SaveAsync(new DnsSettings { Provider = DnsProviderType.Technitium });

        Assert.True(await _service.ClearAsync());
        Assert.Null(await _service.GetAsync());
    }

    [Fact]
    public async Task Clear_WhenNothingSaved_ReturnsFalse()
    {
        Assert.False(await _service.ClearAsync());
    }
}