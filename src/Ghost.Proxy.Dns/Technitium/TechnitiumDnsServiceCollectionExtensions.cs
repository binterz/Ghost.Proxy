using Ghost.Proxy.Core.Dns;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Ghost.Proxy.Dns.Technitium;

public static class TechnitiumDnsServiceCollectionExtensions
{
    public static IServiceCollection AddGhostProxyTechnitiumDns(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<TechnitiumOptions>(configuration.GetSection(TechnitiumOptions.SectionName));

        var validation = configuration.GetSection(TechnitiumOptions.SectionName).Get<TechnitiumOptions>() ?? new TechnitiumOptions();
        _ = BuildApiBaseAddress(validation);

        services.AddHttpClient<TechnitiumDnsProvider>((serviceProvider, client) =>
            client.BaseAddress = BuildApiBaseAddress(serviceProvider.GetRequiredService<IOptions<TechnitiumOptions>>().Value));

        services.AddSingleton<IDnsProvider>(serviceProvider => serviceProvider.GetRequiredService<TechnitiumDnsProvider>());

        return services;
    }

    private static Uri BuildApiBaseAddress(TechnitiumOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ServerUrl))
            throw new InvalidOperationException($"{TechnitiumOptions.SectionName}:ServerUrl must be configured.");

        var url = options.ServerUrl.TrimEnd('/');
        if (!url.EndsWith("/api", StringComparison.OrdinalIgnoreCase))
            url += "/api";

        return new Uri(url + "/");
    }
}