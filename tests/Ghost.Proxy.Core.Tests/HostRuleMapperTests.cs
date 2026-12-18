using Ghost.Proxy.Core.HostRules;

namespace Ghost.Proxy.Core.Tests;

public class HostRuleMapperTests
{
    [Fact]
    public void ToProxyConfig_EnabledRule_ProducesRouteAndCluster()
    {
        var rule = new HostRule
        {
            Hostname = "example.com",
            TargetAddress = "https://backend:5001"
        };

        var (routes, clusters) = HostRuleMapper.ToProxyConfig(new[] { rule });

        var route = Assert.Single(routes);
        var cluster = Assert.Single(clusters);

        Assert.Equal(rule.Hostname, Assert.Single(route.Match.Hosts!));
        Assert.Equal(cluster.ClusterId, route.ClusterId);
        Assert.Equal("https://backend:5001", Assert.Single(cluster.Destinations!).Value.Address);
    }

    [Fact]
    public void ToProxyConfig_DisabledRule_IsSkipped()
    {
        var rule = new HostRule
        {
            Hostname = "example.com",
            TargetAddress = "https://backend:5001",
            Enabled = false
        };

        var (routes, clusters) = HostRuleMapper.ToProxyConfig(new[] { rule });

        Assert.Empty(routes);
        Assert.Empty(clusters);
    }

    [Fact]
    public void ToProxyConfig_WithPathPrefix_SetsCatchAllPath()
    {
        var rule = new HostRule
        {
            Hostname = "example.com",
            PathPrefix = "/api",
            TargetAddress = "https://backend:5001"
        };

        var (routes, _) = HostRuleMapper.ToProxyConfig(new[] { rule });

        var route = Assert.Single(routes);
        Assert.Equal("/api/{**catch-all}", route.Match.Path);
    }

    [Fact]
    public void ToProxyConfig_WithoutPathPrefix_LeavesPathNull()
    {
        var rule = new HostRule
        {
            Hostname = "example.com",
            TargetAddress = "https://backend:5001"
        };

        var (routes, _) = HostRuleMapper.ToProxyConfig(new[] { rule });

        var route = Assert.Single(routes);
        Assert.Null(route.Match.Path);
    }
}
