using Yarp.ReverseProxy.Configuration;
using Ghost.Proxy.Core.HostRules;
using Ghost.Proxy.Core.Observability;
using Microsoft.Extensions.Logging;

namespace Ghost.Proxy.Core.Proxying;

public class ProxyConfigManager(ILogger<ProxyConfigManager> logger, GhostProxyMetrics metrics)
{
    private readonly InMemoryConfigProvider _provider =
        new(Array.Empty<RouteConfig>(), Array.Empty<ClusterConfig>());

    public IProxyConfigProvider ConfigProvider => _provider;

    public void Reload(IEnumerable<HostRule> rules)
    {
        var ruleList = rules.ToList();
        var (routes, clusters) = HostRuleMapper.ToProxyConfig(ruleList);
        _provider.Update(routes, clusters, Guid.NewGuid().ToString("N"));
        metrics.SetHostRuleCount(ruleList.Count);

        logger.LogInformation(
            "Proxy configuration reloaded: {RuleCount} rule(s), {RouteCount} route(s), {ClusterCount} cluster(s).",
            ruleList.Count, routes.Count, clusters.Count);
    }
}