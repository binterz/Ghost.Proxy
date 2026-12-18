using Yarp.ReverseProxy.Configuration;
using Ghost.Proxy.Core.HostRules;

namespace Ghost.Proxy.Core.Proxying;

public class ProxyConfigManager
{
    private readonly InMemoryConfigProvider _provider =
        new(Array.Empty<RouteConfig>(), Array.Empty<ClusterConfig>());

    public IProxyConfigProvider ConfigProvider => _provider;

    public void Reload(IEnumerable<HostRule> rules)
    {
        var (routes, clusters) = HostRuleMapper.ToProxyConfig(rules);
        _provider.Update(routes, clusters, Guid.NewGuid().ToString("N"));
    }
}
