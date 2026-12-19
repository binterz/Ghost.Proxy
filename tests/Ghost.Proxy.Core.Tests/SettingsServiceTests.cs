using Ghost.Proxy.Core.Certificates;
using Ghost.Proxy.Core.Persistence;
using Ghost.Proxy.Core.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ghost.Proxy.Core.Tests;

public class SettingsServiceTests : IDisposable
{
    private readonly string _dbPath;
    private readonly TestDbContextFactory _factory;
    private readonly SettingsService _service;

    public SettingsServiceTests()
    {
        _dbPath = TestDatabase.CreatePath("ghost-proxy-settings-tests");
        var options = new DbContextOptionsBuilder<GhostProxyDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;

        _factory = new TestDbContextFactory(options);
        using var db = _factory.CreateDbContext();
        db.Database.EnsureCreated();

        _service = new SettingsService(_factory, NullLogger<SettingsService>.Instance);
    }

    public void Dispose() => TestDatabase.Delete(_dbPath);

    [Fact]
    public async Task GetOverrides_WhenNoRowSaved_ReturnsNull()
    {
        Assert.Null(await _service.GetOverridesAsync());
    }

    [Fact]
    public async Task Get_WhenNoRowSaved_ReturnsEmptySettings()
    {
        var settings = await _service.GetAsync();

        Assert.Equal(AppSettings.SingletonId, settings.Id);
        Assert.Null(settings.RenewalThresholdDays);
        Assert.Null(settings.AcmeServer);
    }

    [Fact]
    public async Task Save_WhenNoRow_CreatesAndRoundTrips()
    {
        var saved = await _service.SaveAsync(new AppSettings
        {
            RenewalThresholdDays = 45,
            AcmeServer = AcmeServer.LetsEncryptProduction,
            AcmeContactEmail = "ops@example.com",
            Dns01Zone = "example.com",
            Dns01TtlSeconds = 120,
        });

        var loaded = await _service.GetOverridesAsync();

        Assert.Equal(AppSettings.SingletonId, saved.Id);
        Assert.NotNull(loaded);
        Assert.Equal(45, loaded!.RenewalThresholdDays);
        Assert.Equal(AcmeServer.LetsEncryptProduction, loaded.AcmeServer);
        Assert.Equal("ops@example.com", loaded.AcmeContactEmail);
        Assert.Equal("example.com", loaded.Dns01Zone);
        Assert.Equal(120, loaded.Dns01TtlSeconds);
    }

    [Fact]
    public async Task Save_WhenRowExists_UpdatesInPlace()
    {
        await _service.SaveAsync(new AppSettings { RenewalThresholdDays = 45 });
        await _service.SaveAsync(new AppSettings { RenewalThresholdDays = 10, Dns01Zone = "example.com" });

        var loaded = await _service.GetOverridesAsync();

        Assert.NotNull(loaded);
        Assert.Equal(10, loaded!.RenewalThresholdDays);
        Assert.Equal("example.com", loaded.Dns01Zone);

        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal(1, db.AppSettings.Count());
    }

    [Fact]
    public async Task Reset_RemovesTheStoredRow()
    {
        await _service.SaveAsync(new AppSettings { RenewalThresholdDays = 45 });

        Assert.True(await _service.ResetAsync());
        Assert.Null(await _service.GetOverridesAsync());
    }

    [Fact]
    public async Task Reset_WhenNoRowSaved_ReturnsFalse()
    {
        Assert.False(await _service.ResetAsync());
    }
}