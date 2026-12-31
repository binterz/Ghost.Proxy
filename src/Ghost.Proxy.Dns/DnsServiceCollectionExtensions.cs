using Ghost.Proxy.Core.Dns;
using Microsoft.Extensions.DependencyInjection;

namespace Ghost.Proxy.Dns;

public static class DnsServiceCollectionExtensions
{
    internal const string HttpClientName = "ghost-proxy-dns";

    /// <summary>
    /// Registers the database-driven DNS provider. The active provider (Technitium or
    /// Cloudflare) and its credentials are resolved from the DNS settings at use time, so
    /// they can be changed through the management UI without a restart.
    /// </summary>
    public static IServiceCollection AddGhostProxyDns(this IServiceCollection services)
    {
        services.AddHttpClient();
        services.AddSingleton<ConfiguredDnsProvider>();
        services.AddSingleton<IDnsProvider>(serviceProvider => serviceProvider.GetRequiredService<ConfiguredDnsProvider>());
        services.AddSingleton<IDnsRecordManager>(serviceProvider => serviceProvider.GetRequiredService<ConfiguredDnsProvider>());
        return services;
    }
}