using Ghost.Proxy.Core.HostRules;
using Ghost.Proxy.Core.Observability;
using Ghost.Proxy.Core.Persistence;
using Ghost.Proxy.Core.Proxying;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Yarp.ReverseProxy.Configuration;

namespace Ghost.Proxy.Core.Tests;

public class HostRuleServiceTests : IDisposable
{
    private readonly string _dbPath;
    private readonly TestDbContextFactory _factory;
    private readonly ProxyConfigManager _configManager = new(NullLogger<ProxyConfigManager>.Instance, new GhostProxyMetrics());
    private readonly HostRuleService _service;

    public HostRuleServiceTests()
    {
        _dbPath = TestDatabase.CreatePath("ghost-proxy-rule-service-tests");
        var options = new DbContextOptionsBuilder<GhostProxyDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;

        _factory = new TestDbContextFactory(options);
        using var db = _factory.CreateDbContext();
        db.Database.EnsureCreated();

        _service = new HostRuleService(_factory, _configManager, NullLogger<HostRuleService>.Instance);
    }

    public void Dispose() => TestDatabase.Delete(_dbPath);

    [Fact]
    public async Task Update_ChangesFields_PersistsAndReloadsProxyConfig()
    {
        var added = await _service.AddAsync(new HostRule
        {
            Hostname = "old.example.com",
            TargetAddress = "http://old-backend:5000"
        });

        var updated = await _service.UpdateAsync(added.Id, new HostRule
        {
            Hostname = "new.example.com",
            PathPrefix = "/api",
            TargetAddress = "http://new-backend:5001"
        });

        Assert.True(updated);

        var stored = Assert.Single(await _service.ListAsync());
        Assert.Equal("new.example.com", stored.Hostname);
        Assert.Equal("/api", stored.PathPrefix);
        Assert.Equal("http://new-backend:5001", stored.TargetAddress);
        Assert.True(stored.Enabled);

        var provider = (InMemoryConfigProvider)_configManager.ConfigProvider;
        var route = Assert.Single(provider.GetConfig().Routes);
        Assert.Equal("new.example.com", Assert.Single(route.Match.Hosts!));
        Assert.Equal("/api/{**catch-all}", route.Match.Path);

        var cluster = Assert.Single(provider.GetConfig().Clusters);
        Assert.Equal("http://new-backend:5001", Assert.Single(cluster.Destinations!).Value.Address);
    }

    [Fact]
    public async Task Update_UnknownId_ReturnsFalse()
    {
        var updated = await _service.UpdateAsync(Guid.NewGuid(), new HostRule
        {
            Hostname = "example.com",
            TargetAddress = "http://backend:5000"
        });

        Assert.False(updated);
    }

    [Fact]
    public async Task Update_ClearingPathPrefix_RemovesPathMatch()
    {
        var added = await _service.AddAsync(new HostRule
        {
            Hostname = "example.com",
            PathPrefix = "/api",
            TargetAddress = "http://backend:5000"
        });

        await _service.UpdateAsync(added.Id, new HostRule
        {
            Hostname = "example.com",
            TargetAddress = "http://backend:5000"
        });

        var provider = (InMemoryConfigProvider)_configManager.ConfigProvider;
        var route = Assert.Single(provider.GetConfig().Routes);
        Assert.Null(route.Match.Path);
    }
}