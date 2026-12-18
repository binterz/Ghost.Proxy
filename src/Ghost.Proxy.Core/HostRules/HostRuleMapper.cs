using Yarp.ReverseProxy.Configuration;

namespace Ghost.Proxy.Core.HostRules;

public static class HostRuleMapper
{
    public static (IReadOnlyList<RouteConfig> Routes, IReadOnlyList<ClusterConfig> Clusters) ToProxyConfig(
        IEnumerable<HostRule> rules)
    {
        var routes = new List<RouteConfig>();
        var clusters = new List<ClusterConfig>();

        foreach (var rule in rules.Where(r => r.Enabled))
        {
            var clusterId = $"cluster-{rule.Id:N}";
            var routeId = $"route-{rule.Id:N}";

            clusters.Add(new ClusterConfig
            {
                ClusterId = clusterId,
                Destinations = new Dictionary<string, DestinationConfig>
                {
                    ["default"] = new DestinationConfig { Address = rule.TargetAddress }
                }
            });

            string? path = null;
            if (!string.IsNullOrWhiteSpace(rule.PathPrefix))
            {
                path = $"{rule.PathPrefix.TrimEnd('/')}/{{**catch-all}}";
            }

            var match = new RouteMatch { Hosts = new[] { rule.Hostname }, Path = path };

            routes.Add(new RouteConfig
            {
                RouteId = routeId,
                ClusterId = clusterId,
                Match = match
            });
        }

        return (routes, clusters);
    }
}
